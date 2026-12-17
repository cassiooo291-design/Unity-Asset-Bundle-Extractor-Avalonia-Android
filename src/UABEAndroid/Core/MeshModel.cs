using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace UABEAndroid
{
    // Geometria estática de um Mesh, já no sistema de coordenadas de OBJ/glTF
    // (o Unity é canhoto: inverte-se o X e a ordem dos triângulos).
    public class MeshModel
    {
        public string Name = "mesh";
        public float[] Positions = Array.Empty<float>();   // 3 por vértice
        public float[]? Normals;                           // 3 por vértice
        public float[]? Uvs;                               // 2 por vértice, origem em baixo
        public List<int[]> SubMeshes = new List<int[]>();  // índices de triângulos

        // caixa que envolve o modelo: min x,y,z e max x,y,z
        public float[] GetBounds()
        {
            float[] b = { float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < VertexCount; i++)
                for (int k = 0; k < 3; k++)
                {
                    b[k] = Math.Min(b[k], Positions[i * 3 + k]);
                    b[k + 3] = Math.Max(b[k + 3], Positions[i * 3 + k]);
                }
            return b;
        }

        // Escala uniforme (a forma não deforma) para que a maior dimensão fique igual à do original,
        // e desloca para que os centros das caixas coincidam. Devolve o fator usado.
        public float FitTo(MeshModel original)
        {
            if (VertexCount == 0 || original.VertexCount == 0)
                return 1;
            float[] mine = GetBounds();
            float[] target = original.GetBounds();
            float mineSize = 0, targetSize = 0;
            for (int k = 0; k < 3; k++)
            {
                mineSize = Math.Max(mineSize, mine[k + 3] - mine[k]);
                targetSize = Math.Max(targetSize, target[k + 3] - target[k]);
            }
            if (mineSize <= 1e-9f || targetSize <= 1e-9f)
                return 1;
            float factor = targetSize / mineSize;
            for (int i = 0; i < VertexCount; i++)
                for (int k = 0; k < 3; k++)
                {
                    float centerMine = (mine[k] + mine[k + 3]) / 2;
                    float centerTarget = (target[k] + target[k + 3]) / 2;
                    Positions[i * 3 + k] = (Positions[i * 3 + k] - centerMine) * factor + centerTarget;
                }
            return factor;
        }

        public int VertexCount => Positions.Length / 3;
        public int TriangleCount => SubMeshes.Sum(s => s.Length) / 3;

        public void SaveObj(string path)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            using StreamWriter writer = new StreamWriter(path, false, new UTF8Encoding(false));
            writer.WriteLine("# UABE Android");
            writer.WriteLine("o " + Name.Replace(' ', '_'));
            for (int i = 0; i < VertexCount; i++)
                writer.WriteLine(string.Format(c, "v {0} {1} {2}", Positions[i * 3], Positions[i * 3 + 1], Positions[i * 3 + 2]));
            if (Uvs != null)
                for (int i = 0; i < VertexCount; i++)
                    writer.WriteLine(string.Format(c, "vt {0} {1}", Uvs[i * 2], Uvs[i * 2 + 1]));
            if (Normals != null)
                for (int i = 0; i < VertexCount; i++)
                    writer.WriteLine(string.Format(c, "vn {0} {1} {2}", Normals[i * 3], Normals[i * 3 + 1], Normals[i * 3 + 2]));

            for (int s = 0; s < SubMeshes.Count; s++)
            {
                writer.WriteLine("g parte_" + s);
                int[] indices = SubMeshes[s];
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    writer.Write("f");
                    for (int k = 0; k < 3; k++)
                    {
                        string n = (indices[i + k] + 1).ToString(c);
                        writer.Write(' ');
                        writer.Write(n);
                        if (Uvs != null || Normals != null)
                            writer.Write("/" + (Uvs != null ? n : "") + (Normals != null ? "/" + n : ""));
                    }
                    writer.WriteLine();
                }
            }
        }

        public void SaveGlb(string path)
        {
            using MemoryStream binary = new MemoryStream();
            BinaryWriter data = new BinaryWriter(binary);
            JArray views = new JArray(), accessors = new JArray(), primitives = new JArray();

            int AddView(int start, int target)
            {
                views.Add(new JObject
                {
                    ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = (int)binary.Position - start, ["target"] = target
                });
                return views.Count - 1;
            }

            int AddFloats(float[] values, int components, string type, bool bounds)
            {
                int start = (int)binary.Position;
                foreach (float value in values)
                    data.Write(value);
                JObject accessor = new JObject
                {
                    ["bufferView"] = AddView(start, 34962), ["componentType"] = 5126,
                    ["count"] = values.Length / components, ["type"] = type
                };
                if (bounds)
                {
                    float[] min = Enumerable.Repeat(float.MaxValue, components).ToArray();
                    float[] max = Enumerable.Repeat(float.MinValue, components).ToArray();
                    for (int i = 0; i < values.Length; i++)
                    {
                        min[i % components] = Math.Min(min[i % components], values[i]);
                        max[i % components] = Math.Max(max[i % components], values[i]);
                    }
                    accessor["min"] = new JArray(min);
                    accessor["max"] = new JArray(max);
                }
                accessors.Add(accessor);
                return accessors.Count - 1;
            }

            JObject attributes = new JObject { ["POSITION"] = AddFloats(Positions, 3, "VEC3", true) };
            if (Normals != null)
            {
                // o glTF exige normais unitárias
                float[] unit = new float[Normals.Length];
                for (int i = 0; i + 2 < Normals.Length; i += 3)
                {
                    float x = Normals[i], y = Normals[i + 1], z = Normals[i + 2];
                    float length = MathF.Sqrt(x * x + y * y + z * z);
                    if (length < 1e-6f) { x = 0; y = 0; z = 1; length = 1; }
                    unit[i] = x / length; unit[i + 1] = y / length; unit[i + 2] = z / length;
                }
                attributes["NORMAL"] = AddFloats(unit, 3, "VEC3", false);
            }
            if (Uvs != null)
            {
                // no glTF a origem das UV fica em cima
                float[] flipped = (float[])Uvs.Clone();
                for (int i = 1; i < flipped.Length; i += 2)
                    flipped[i] = 1 - flipped[i];
                attributes["TEXCOORD_0"] = AddFloats(flipped, 2, "VEC2", false);
            }

            foreach (int[] indices in SubMeshes.Where(s => s.Length > 0))
            {
                int start = (int)binary.Position;
                foreach (int index in indices)
                    data.Write((uint)index);
                accessors.Add(new JObject
                {
                    ["bufferView"] = AddView(start, 34963), ["componentType"] = 5125,
                    ["count"] = indices.Length, ["type"] = "SCALAR"
                });
                primitives.Add(new JObject { ["attributes"] = attributes.DeepClone(), ["indices"] = accessors.Count - 1 });
            }

            JObject root = new JObject
            {
                ["asset"] = new JObject { ["version"] = "2.0", ["generator"] = "UABE Android" },
                ["scene"] = 0,
                ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0) }),
                ["nodes"] = new JArray(new JObject { ["mesh"] = 0, ["name"] = Name }),
                ["meshes"] = new JArray(new JObject { ["name"] = Name, ["primitives"] = primitives }),
                ["accessors"] = accessors,
                ["bufferViews"] = views,
                ["buffers"] = new JArray(new JObject { ["byteLength"] = (int)binary.Length })
            };

            byte[] json = Encoding.UTF8.GetBytes(root.ToString(Newtonsoft.Json.Formatting.None));
            int jsonLength = (json.Length + 3) & ~3;
            int binaryLength = ((int)binary.Length + 3) & ~3;

            using BinaryWriter output = new BinaryWriter(File.Create(path));
            output.Write(0x46546C67u); // "glTF"
            output.Write(2u);
            output.Write(12 + 8 + jsonLength + 8 + binaryLength);
            output.Write(jsonLength);
            output.Write(0x4E4F534Au); // "JSON"
            output.Write(json);
            for (int i = json.Length; i < jsonLength; i++)
                output.Write((byte)' ');
            output.Write(binaryLength);
            output.Write(0x004E4942u); // "BIN"
            output.Write(binary.ToArray());
            for (int i = (int)binary.Length; i < binaryLength; i++)
                output.Write((byte)0);
        }
    }
}
