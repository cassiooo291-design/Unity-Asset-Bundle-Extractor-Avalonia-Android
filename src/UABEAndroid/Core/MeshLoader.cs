using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace UABEAndroid
{
    // Lê modelos OBJ e GLB para um MeshModel (sistema de coordenadas de OBJ/glTF, UV com origem em baixo).
    public static class MeshLoader
    {
        // fileName é o nome original do ficheiro escolhido (o caminho pode ser uma cópia temporária sem extensão)
        public static MeshModel Load(string path, string? fileName = null)
        {
            string label = fileName ?? path;
            string name = Path.GetFileNameWithoutExtension(label);
            string extension = Path.GetExtension(label).ToLowerInvariant();
            MeshModel model = extension switch
            {
                ".obj" => LoadObj(File.ReadAllText(path), name),
                ".glb" => LoadGlb(File.ReadAllBytes(path), name),
                _ => throw new NotSupportedException("Escolhe um ficheiro .obj ou .glb.")
            };
            Finish(model);
            return model;
        }

        // normais em falta calculam-se a partir dos triângulos
        private static void Finish(MeshModel model)
        {
            if (model.VertexCount == 0 || model.TriangleCount == 0)
                throw new InvalidDataException("O modelo não tem triângulos.");
            foreach (int[] indices in model.SubMeshes)
                foreach (int index in indices)
                    if (index < 0 || index >= model.VertexCount)
                        throw new InvalidDataException("O modelo tem um índice inválido.");
            if (model.Positions.Any(v => !float.IsFinite(v)))
                throw new InvalidDataException("O modelo tem posições inválidas.");
            model.Normals ??= ComputeNormals(model);
        }

        public static float[] ComputeNormals(MeshModel model)
        {
            float[] n = new float[model.Positions.Length];
            float[] p = model.Positions;
            foreach (int[] indices in model.SubMeshes)
            {
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    int a = indices[i] * 3, b = indices[i + 1] * 3, c = indices[i + 2] * 3;
                    float ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
                    float vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                    float x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
                    foreach (int k in new[] { a, b, c })
                    {
                        n[k] += x;
                        n[k + 1] += y;
                        n[k + 2] += z;
                    }
                }
            }
            for (int i = 0; i + 2 < n.Length; i += 3)
            {
                float length = MathF.Sqrt(n[i] * n[i] + n[i + 1] * n[i + 1] + n[i + 2] * n[i + 2]);
                if (length < 1e-12f)
                {
                    n[i] = 0; n[i + 1] = 1; n[i + 2] = 0;
                }
                else
                {
                    n[i] /= length; n[i + 1] /= length; n[i + 2] /= length;
                }
            }
            return n;
        }

        // ---------- OBJ ----------

        public static MeshModel LoadObj(string text, string name)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            List<float> positions = new List<float>(), uvs = new List<float>(), normals = new List<float>();
            List<float> outPositions = new List<float>(), outUvs = new List<float>(), outNormals = new List<float>();
            Dictionary<(int, int, int), int> vertices = new Dictionary<(int, int, int), int>();
            Dictionary<string, List<int>> groups = new Dictionary<string, List<int>>();
            List<string> order = new List<string>();
            string group = "", material = "";
            bool anyNormal = false, anyUv = false;

            int Resolve(string token, int count)
            {
                if (token.Length == 0)
                    return -1;
                int value = int.Parse(token, c);
                int index = value > 0 ? value - 1 : count + value;
                if (index < 0 || index >= count)
                    throw new InvalidDataException("O OBJ tem um índice fora dos limites.");
                return index;
            }

            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                switch (t[0])
                {
                    case "v" when t.Length >= 4:
                        for (int k = 1; k <= 3; k++)
                            positions.Add(float.Parse(t[k], c));
                        break;
                    case "vt" when t.Length >= 3:
                        uvs.Add(float.Parse(t[1], c));
                        uvs.Add(float.Parse(t[2], c));
                        break;
                    case "vn" when t.Length >= 4:
                        for (int k = 1; k <= 3; k++)
                            normals.Add(float.Parse(t[k], c));
                        break;
                    case "g":
                    case "o":
                        // "o" só dá nome ao objeto; os materiais é que separam as partes
                        if (t[0] == "g")
                            group = line.Length > 1 ? line.Substring(1).Trim() : "";
                        break;
                    case "usemtl":
                        material = line.Substring(6).Trim();
                        break;
                    case "f" when t.Length >= 4:
                    {
                        int[] corner = new int[t.Length - 1];
                        for (int k = 1; k < t.Length; k++)
                        {
                            string[] parts = t[k].Split('/');
                            int v = Resolve(parts[0], positions.Count / 3);
                            int vt = parts.Length > 1 ? Resolve(parts[1], uvs.Count / 2) : -1;
                            int vn = parts.Length > 2 ? Resolve(parts[2], normals.Count / 3) : -1;
                            if (v < 0)
                                throw new InvalidDataException("O OBJ tem uma face sem vértice.");
                            if (!vertices.TryGetValue((v, vt, vn), out int index))
                            {
                                index = outPositions.Count / 3;
                                vertices[(v, vt, vn)] = index;
                                outPositions.AddRange(positions.Skip(v * 3).Take(3));
                                if (vt >= 0) { outUvs.AddRange(uvs.Skip(vt * 2).Take(2)); anyUv = true; }
                                else outUvs.AddRange(new[] { 0f, 0f });
                                if (vn >= 0) { outNormals.AddRange(normals.Skip(vn * 3).Take(3)); anyNormal = true; }
                                else outNormals.AddRange(new[] { 0f, 0f, 0f });
                            }
                            corner[k - 1] = index;
                        }

                        string key = group + "\u0001" + material;
                        if (!groups.TryGetValue(key, out List<int>? list))
                        {
                            list = new List<int>();
                            groups[key] = list;
                            order.Add(key);
                        }
                        for (int k = 1; k + 1 < corner.Length; k++)
                        {
                            list.Add(corner[0]);
                            list.Add(corner[k]);
                            list.Add(corner[k + 1]);
                        }
                        break;
                    }
                }
            }

            MeshModel model = new MeshModel { Name = name, Positions = outPositions.ToArray() };
            if (anyUv)
                model.Uvs = outUvs.ToArray();
            if (anyNormal && !HasEmptyNormal(outNormals))
                model.Normals = outNormals.ToArray();
            foreach (string key in order)
                model.SubMeshes.Add(groups[key].ToArray());
            return model;
        }

        private static bool HasEmptyNormal(List<float> normals)
        {
            for (int i = 0; i + 2 < normals.Count; i += 3)
                if (normals[i] == 0 && normals[i + 1] == 0 && normals[i + 2] == 0)
                    return true;
            return false;
        }

        // ---------- GLB ----------

        public static MeshModel LoadGlb(byte[] data, string name)
        {
            if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67u)
                throw new InvalidDataException("Isto não é um ficheiro GLB.");

            JObject? root = null;
            byte[] binary = Array.Empty<byte>();
            int position = 12;
            while (position + 8 <= data.Length)
            {
                int length = BitConverter.ToInt32(data, position);
                uint type = BitConverter.ToUInt32(data, position + 4);
                position += 8;
                if (length < 0 || position + length > data.Length)
                    throw new InvalidDataException("O GLB está incompleto.");
                if (type == 0x4E4F534Au)
                    root = JObject.Parse(Encoding.UTF8.GetString(data, position, length));
                else if (type == 0x004E4942u && binary.Length == 0)
                    binary = data.AsSpan(position, length).ToArray();
                position += length;
            }
            if (root == null)
                throw new InvalidDataException("O GLB não tem descrição do modelo.");

            JArray accessors = (JArray?)root["accessors"] ?? new JArray();
            JArray views = (JArray?)root["bufferViews"] ?? new JArray();

            float[] ReadAccessor(int index, out int components)
            {
                JToken accessor = accessors[index]!;
                if (accessor["sparse"] != null || accessor["bufferView"] == null)
                    throw new NotSupportedException("O GLB usa dados esparsos, não suportados.");
                JToken view = views[(int)accessor["bufferView"]!]!;
                if ((int?)view["buffer"] is int buffer && buffer != 0)
                    throw new NotSupportedException("O GLB usa vários buffers.");

                components = (string?)accessor["type"] switch
                {
                    "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => throw new NotSupportedException("Tipo de dados do GLB não suportado.")
                };
                int componentType = (int)accessor["componentType"]!;
                int size = componentType switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new NotSupportedException("Tipo de dados do GLB não suportado.") };
                bool normalized = (bool?)accessor["normalized"] ?? false;
                int count = (int)accessor["count"]!;
                int start = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
                int stride = (int?)view["byteStride"] ?? components * size;
                if (stride == 0)
                    stride = components * size;

                float[] result = new float[count * components];
                for (int i = 0; i < count; i++)
                {
                    for (int k = 0; k < components; k++)
                    {
                        int at = start + i * stride + k * size;
                        if (at + size > binary.Length)
                            throw new InvalidDataException("O GLB tem dados fora dos limites.");
                        float value = componentType switch
                        {
                            5126 => BitConverter.ToSingle(binary, at),
                            5125 => BitConverter.ToUInt32(binary, at),
                            5123 => normalized ? BitConverter.ToUInt16(binary, at) / 65535f : BitConverter.ToUInt16(binary, at),
                            5122 => normalized ? Math.Max(BitConverter.ToInt16(binary, at) / 32767f, -1f) : BitConverter.ToInt16(binary, at),
                            5121 => normalized ? binary[at] / 255f : binary[at],
                            _ => normalized ? Math.Max((sbyte)binary[at] / 127f, -1f) : (sbyte)binary[at]
                        };
                        result[i * components + k] = value;
                    }
                }
                return result;
            }

            List<float> positions = new List<float>(), normals = new List<float>(), uvs = new List<float>();
            MeshModel model = new MeshModel { Name = name };
            bool allNormals = true, allUvs = true;
            Dictionary<string, (int Base, int Count)> loaded = new();

            foreach (JToken mesh in (JArray?)root["meshes"] ?? new JArray())
            {
                foreach (JToken primitive in (JArray?)mesh["primitives"] ?? new JArray())
                {
                    int mode = (int?)primitive["mode"] ?? 4;
                    if (mode != 4)
                        continue;
                    JToken? attributes = primitive["attributes"];
                    if (attributes?["POSITION"] == null)
                        continue;

                    // várias partes podem partilhar os mesmos vértices (como no GLB gravado pela app)
                    string key = $"{(int)attributes["POSITION"]!}/{(int?)attributes["NORMAL"]}/{(int?)attributes["TEXCOORD_0"]}";
                    int vertexCount;
                    if (!loaded.TryGetValue(key, out (int Base, int Count) known))
                    {
                        int baseVertex0 = positions.Count / 3;
                        float[] p = ReadAccessor((int)attributes["POSITION"]!, out _);
                        vertexCount = p.Length / 3;
                        positions.AddRange(p);

                        if (attributes["NORMAL"] != null)
                            normals.AddRange(ReadAccessor((int)attributes["NORMAL"]!, out _));
                        else
                        {
                            allNormals = false;
                            normals.AddRange(new float[vertexCount * 3]);
                        }

                        if (attributes["TEXCOORD_0"] != null)
                        {
                            float[] uv = ReadAccessor((int)attributes["TEXCOORD_0"]!, out _);
                            for (int i = 1; i < uv.Length; i += 2)
                                uv[i] = 1 - uv[i];
                            uvs.AddRange(uv);
                        }
                        else
                        {
                            allUvs = false;
                            uvs.AddRange(new float[vertexCount * 2]);
                        }
                        known = (baseVertex0, vertexCount);
                        loaded[key] = known;
                    }
                    int baseVertex = known.Base;
                    vertexCount = known.Count;

                    int[] indices;
                    if (primitive["indices"] != null)
                        indices = ReadAccessor((int)primitive["indices"]!, out _).Select(v => (int)v + baseVertex).ToArray();
                    else
                        indices = Enumerable.Range(baseVertex, vertexCount).ToArray();
                    model.SubMeshes.Add(indices.Take(indices.Length / 3 * 3).ToArray());
                }
            }

            model.Positions = positions.ToArray();
            if (allNormals && normals.Count > 0)
                model.Normals = normals.ToArray();
            if (allUvs && uvs.Count > 0)
                model.Uvs = uvs.ToArray();
            return model;
        }
    }
}
