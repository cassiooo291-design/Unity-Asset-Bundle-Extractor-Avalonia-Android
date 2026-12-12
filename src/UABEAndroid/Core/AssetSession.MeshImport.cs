using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;

namespace UABEAndroid
{
    public sealed partial class AssetSession
    {
        // Substitui a geometria de um Mesh por um modelo OBJ/GLB. Só malhas rígidas (sem ossos nem blend shapes).
        // As submalhas do modelo passam a ser as do Mesh, pela mesma ordem dos materiais.
        public void ReplaceMesh(AssetItem item, MeshModel model)
        {
            if (item.TypeName != "Mesh")
                throw new NotSupportedException("Só é possível importar modelos para um Mesh.");

            int vertexCount = model.VertexCount;
            if (vertexCount == 0 || model.TriangleCount == 0)
                throw new InvalidDataException("O modelo não tem triângulos.");
            if (vertexCount > 2_000_000)
                throw new NotSupportedException("O modelo é demasiado grande para o telemóvel.");

            AssetTypeValueField fields = ReadMediaFields(item);
            int major = int.TryParse(GetUnityVersion(item.File).Split('.')[0], out int parsed) ? parsed : 2019;

            AssetTypeValueField vertexData = fields["m_VertexData"];
            if (vertexData.IsDummy || vertexData["m_Channels.Array"].IsDummy || fields["m_SubMeshes.Array"].IsDummy)
                throw new NotSupportedException("Este formato de modelo é demasiado antigo.");
            if (!fields["m_MeshCompression"].IsDummy && fields["m_MeshCompression"].AsInt != 0)
                throw new NotSupportedException("Este modelo usa compressão de malha, ainda não suportada.");
            if (!fields["m_Skin.Array"].IsDummy && fields["m_Skin.Array"].Children.Count > 0)
                throw new NotSupportedException("Este modelo tem ossos (personagem animada). Só se importam modelos rígidos, como as cabeças.");
            if (!fields["m_BindPose.Array"].IsDummy && fields["m_BindPose.Array"].Children.Count > 0)
                throw new NotSupportedException("Este modelo tem ossos (personagem animada). Só se importam modelos rígidos, como as cabeças.");
            AssetTypeValueField shapes = fields["m_Shapes.vertices.Array"];
            if (!shapes.IsDummy && shapes.Children.Count > 0)
                throw new NotSupportedException("Este modelo tem blend shapes, não suportadas na importação.");
            if (model.SubMeshes.Count == 0 || model.SubMeshes.Count > 16)
                throw new NotSupportedException("O modelo tem de ter entre 1 e 16 partes (materiais).");
            if (fields["m_SubMeshes.Array"].Children.Count == 0)
                throw new NotSupportedException("Este Mesh não tem submalhas para servir de modelo.");

            int uvChannel = major >= 2018 ? 4 : 3;
            int tangentChannel = major >= 2018 ? 2 : 5;
            List<AssetTypeValueField> channels = vertexData["m_Channels.Array"].Children;
            if (channels.Count <= Math.Max(uvChannel, tangentChannel))
                throw new NotSupportedException("Este formato de modelo não é suportado.");

            // do espaço OBJ/glTF para o do Unity: inverte-se o X e a ordem dos triângulos
            float[] position = (float[])model.Positions.Clone();
            float[] normal = (float[])(model.Normals ?? MeshLoader.ComputeNormals(model)).Clone();
            for (int i = 0; i < position.Length; i += 3)
            {
                position[i] = -position[i];
                normal[i] = -normal[i];
            }
            float[] uv = model.Uvs ?? new float[vertexCount * 2];

            List<int[]> parts = new List<int[]>();
            foreach (int[] source in model.SubMeshes)
            {
                int[] triangles = new int[source.Length / 3 * 3];
                for (int i = 0; i + 2 < source.Length; i += 3)
                {
                    triangles[i] = source[i + 2];
                    triangles[i + 1] = source[i + 1];
                    triangles[i + 2] = source[i];
                }
                parts.Add(triangles);
            }
            float[] tangent = ComputeTangents(position, normal, uv, parts);

            // um só stream: posição, normal, tangente e UV
            int stride = 12 + 12 + 16 + 8;
            byte[] vertices = new byte[vertexCount * stride];
            for (int v = 0; v < vertexCount; v++)
            {
                int at = v * stride;
                WriteFloats(vertices, at, position, v * 3, 3);
                WriteFloats(vertices, at + 12, normal, v * 3, 3);
                WriteFloats(vertices, at + 24, tangent, v * 4, 4);
                WriteFloats(vertices, at + 40, uv, v * 2, 2);
            }

            bool wide = vertexCount > 65535;
            int indexSize = wide ? 4 : 2;
            using MemoryStream indexStream = new MemoryStream();
            using BinaryWriter indexWriter = new BinaryWriter(indexStream);
            List<(int First, int Count, int Min, int Max, float[] Bounds)> subMeshes = new();
            foreach (int[] triangles in parts)
            {
                int first = (int)indexStream.Position;
                int min = int.MaxValue, max = 0;
                float[] bounds = { float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue };
                foreach (int index in triangles)
                {
                    if (index < 0 || index >= vertexCount)
                        throw new InvalidDataException("O modelo tem um índice inválido.");
                    if (wide) indexWriter.Write((uint)index); else indexWriter.Write((ushort)index);
                    min = Math.Min(min, index);
                    max = Math.Max(max, index);
                    for (int k = 0; k < 3; k++)
                    {
                        bounds[k] = Math.Min(bounds[k], position[index * 3 + k]);
                        bounds[k + 3] = Math.Max(bounds[k + 3], position[index * 3 + k]);
                    }
                }
                if (triangles.Length == 0)
                {
                    min = 0;
                    bounds = new float[6];
                }
                subMeshes.Add((first, triangles.Length, min, max, bounds));
            }
            indexWriter.Flush();

            // ---------- escrever nos campos ----------
            for (int i = 0; i < channels.Count; i++)
            {
                AssetTypeValueField channel = channels[i];
                bool used = i == 0 || i == 1 || i == tangentChannel || i == uvChannel;
                channel["stream"].AsInt = 0;
                channel["format"].AsInt = 0;
                channel["offset"].AsInt = i == 0 ? 0 : i == 1 ? 12 : i == tangentChannel ? 24 : i == uvChannel ? 40 : 0;
                channel["dimension"].AsInt = !used ? 0 : i == 0 || i == 1 ? 3 : i == tangentChannel ? 4 : 2;
            }
            vertexData["m_VertexCount"].AsUInt = (uint)vertexCount;
            vertexData["m_DataSize"].AsByteArray = vertices;

            fields["m_IndexBuffer.Array"].AsByteArray = indexStream.ToArray();
            if (!fields["m_IndexFormat"].IsDummy)
                fields["m_IndexFormat"].AsInt = wide ? 1 : 0;

            AssetTypeValueField list = fields["m_SubMeshes.Array"];
            while (list.Children.Count > subMeshes.Count)
                list.Children.RemoveAt(list.Children.Count - 1);
            while (list.Children.Count < subMeshes.Count)
                list.Children.Add(ReadMediaFields(item)["m_SubMeshes.Array"].Children[0]);

            float[] all = { float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue };
            for (int s = 0; s < subMeshes.Count; s++)
            {
                var sub = subMeshes[s];
                AssetTypeValueField field = list.Children[s];
                field["firstByte"].AsUInt = (uint)sub.First;
                field["indexCount"].AsUInt = (uint)(sub.Count);
                if (!field["topology"].IsDummy)
                    field["topology"].AsInt = 0;
                if (!field["baseVertex"].IsDummy)
                    field["baseVertex"].AsUInt = 0;
                if (!field["firstVertex"].IsDummy)
                    field["firstVertex"].AsUInt = (uint)sub.Min;
                if (!field["vertexCount"].IsDummy)
                    field["vertexCount"].AsUInt = (uint)(sub.Count == 0 ? 0 : sub.Max - sub.Min + 1);
                SetBounds(field["localAABB"], sub.Bounds);
                for (int k = 0; k < 3; k++)
                {
                    all[k] = Math.Min(all[k], sub.Bounds[k]);
                    all[k + 3] = Math.Max(all[k + 3], sub.Bounds[k + 3]);
                }
            }
            SetBounds(fields["m_LocalAABB"], all);

            // dados antigos que deixaram de servir
            foreach (string name in new[] { "m_BakedConvexCollider.Array", "m_BakedTriangleCollider.Array" })
            {
                AssetTypeValueField collider = fields[name];
                if (!collider.IsDummy)
                    collider.AsByteArray = Array.Empty<byte>();
            }

            AssetTypeValueField stream = fields["m_StreamData"];
            if (!stream.IsDummy)
            {
                stream["offset"].AsInt = 0;
                stream["size"].AsInt = 0;
                stream["path"].AsString = "";
            }

            Apply(item, fields.WriteToByteArray());
        }

        private static void SetBounds(AssetTypeValueField box, float[] b)
        {
            if (box.IsDummy)
                return;
            string[] axis = { "x", "y", "z" };
            for (int k = 0; k < 3; k++)
            {
                float min = b[k] > b[k + 3] ? 0 : b[k], max = b[k] > b[k + 3] ? 0 : b[k + 3];
                box["m_Center"][axis[k]].AsFloat = (min + max) / 2;
                box["m_Extent"][axis[k]].AsFloat = (max - min) / 2;
            }
        }

        private static void WriteFloats(byte[] target, int at, float[] source, int from, int count)
        {
            for (int i = 0; i < count; i++)
                BitConverter.GetBytes(source[from + i]).CopyTo(target, at + i * 4);
        }

        // Tangentes pela direção da textura (como o Unity), no espaço do Unity.
        internal static float[] ComputeTangents(float[] p, float[] n, float[] uv, List<int[]> parts)
        {
            int count = p.Length / 3;
            float[] tan1 = new float[count * 3], tan2 = new float[count * 3];
            foreach (int[] triangles in parts)
            {
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                    float x1 = p[b * 3] - p[a * 3], y1 = p[b * 3 + 1] - p[a * 3 + 1], z1 = p[b * 3 + 2] - p[a * 3 + 2];
                    float x2 = p[c * 3] - p[a * 3], y2 = p[c * 3 + 1] - p[a * 3 + 1], z2 = p[c * 3 + 2] - p[a * 3 + 2];
                    float s1 = uv[b * 2] - uv[a * 2], t1 = uv[b * 2 + 1] - uv[a * 2 + 1];
                    float s2 = uv[c * 2] - uv[a * 2], t2 = uv[c * 2 + 1] - uv[a * 2 + 1];
                    float det = s1 * t2 - s2 * t1;
                    if (MathF.Abs(det) < 1e-12f)
                        continue;
                    float r = 1f / det;
                    float sx = (t2 * x1 - t1 * x2) * r, sy = (t2 * y1 - t1 * y2) * r, sz = (t2 * z1 - t1 * z2) * r;
                    float tx = (s1 * x2 - s2 * x1) * r, ty = (s1 * y2 - s2 * y1) * r, tz = (s1 * z2 - s2 * z1) * r;
                    foreach (int v in new[] { a, b, c })
                    {
                        tan1[v * 3] += sx; tan1[v * 3 + 1] += sy; tan1[v * 3 + 2] += sz;
                        tan2[v * 3] += tx; tan2[v * 3 + 1] += ty; tan2[v * 3 + 2] += tz;
                    }
                }
            }

            float[] result = new float[count * 4];
            for (int v = 0; v < count; v++)
            {
                float nx = n[v * 3], ny = n[v * 3 + 1], nz = n[v * 3 + 2];
                float tx = tan1[v * 3], ty = tan1[v * 3 + 1], tz = tan1[v * 3 + 2];
                float dot = nx * tx + ny * ty + nz * tz;
                float ox = tx - nx * dot, oy = ty - ny * dot, oz = tz - nz * dot;
                float length = MathF.Sqrt(ox * ox + oy * oy + oz * oz);
                if (length < 1e-9f)
                {
                    // sem UV úteis: uma tangente qualquer perpendicular à normal
                    ox = MathF.Abs(nx) < 0.9f ? 1 : 0;
                    oy = MathF.Abs(nx) < 0.9f ? 0 : 1;
                    oz = 0;
                    dot = nx * ox + ny * oy;
                    ox -= nx * dot; oy -= ny * dot; oz -= nz * dot;
                    length = MathF.Sqrt(ox * ox + oy * oy + oz * oz);
                    if (length < 1e-9f) { ox = 1; oy = 0; oz = 0; length = 1; }
                }
                float cx = ny * oz - nz * oy, cy = nz * ox - nx * oz, cz = nx * oy - ny * ox;
                float w = cx * tan2[v * 3] + cy * tan2[v * 3 + 1] + cz * tan2[v * 3 + 2] < 0 ? -1f : 1f;
                result[v * 4] = ox / length;
                result[v * 4 + 1] = oy / length;
                result[v * 4 + 2] = oz / length;
                result[v * 4 + 3] = w;
            }
            return result;
        }
    }
}
