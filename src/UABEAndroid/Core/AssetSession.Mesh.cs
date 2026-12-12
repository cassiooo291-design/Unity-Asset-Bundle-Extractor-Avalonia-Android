using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;

namespace UABEAndroid
{
    public sealed partial class AssetSession
    {
        private record Channel(int Stream, int Offset, int Format, int Dimension);

        public MeshModel ReadMesh(AssetItem item)
        {
            AssetTypeValueField fields = ReadMediaFields(item);
            int major = int.TryParse(GetUnityVersion(item.File).Split('.')[0], out int parsed) ? parsed : 2019;

            AssetTypeValueField vertexData = fields["m_VertexData"];
            if (vertexData.IsDummy || vertexData["m_Channels"].IsDummy)
                throw new NotSupportedException("Este formato de modelo é demasiado antigo.");

            int vertexCount = (int)vertexData["m_VertexCount"].AsUInt;
            if (vertexCount <= 0)
            {
                throw new NotSupportedException(
                    !fields["m_MeshCompression"].IsDummy && fields["m_MeshCompression"].AsInt != 0
                        ? "Este modelo usa compressão de malha, ainda não suportada."
                        : "Este modelo não tem vértices.");
            }
            if (vertexCount > 2_000_000)
                throw new NotSupportedException("O modelo é demasiado grande para o telemóvel.");

            List<Channel> channels = vertexData["m_Channels.Array"].Children.Select(c => new Channel(
                c["stream"].AsInt, c["offset"].AsInt, c["format"].AsInt, c["dimension"].AsInt & 0xF)).ToList();

            ResourceRef? resource = FindResource(fields, "Mesh");
            byte[] vertices = resource != null ? ReadResource(item.File, resource) : vertexData["m_DataSize"].AsByteArray;

            // tamanho em bytes de cada componente, conforme a versão do Unity
            int FormatSize(int format)
            {
                if (major >= 2019)
                    return format switch { 0 or 10 or 11 => 4, 1 or 4 or 5 or 8 or 9 => 2, _ => 1 };
                if (major >= 2017)
                    return format switch { 0 or 11 or 12 => 4, 1 or 5 or 6 or 9 or 10 => 2, _ => 1 };
                return format switch { 0 or 4 => 4, 1 => 2, _ => 1 };
            }

            // formato "Color" antigo: uma dimensão que ocupa 4 bytes
            int Dimension(Channel c) => major < 2019 && c.Format == 2 && c.Dimension == 1 ? 4 : c.Dimension;

            int streamCount = channels.Where(c => c.Dimension > 0).Select(c => c.Stream).DefaultIfEmpty(0).Max() + 1;
            int[] streamOffset = new int[streamCount];
            int[] stride = new int[streamCount];
            long position = 0;
            for (int s = 0; s < streamCount; s++)
            {
                foreach (Channel c in channels.Where(c => c.Stream == s && c.Dimension > 0))
                    stride[s] = Math.Max(stride[s], c.Offset + Dimension(c) * FormatSize(c.Format));
                stride[s] = (stride[s] + 3) & ~3;
                streamOffset[s] = (int)position;
                position += (long)vertexCount * stride[s];
                position = (position + 15) & ~15L;
            }

            float Read(int format, int offset)
            {
                if (format == 0)
                    return BitConverter.ToSingle(vertices, offset);
                if (format == 1)
                    return (float)BitConverter.ToHalf(vertices, offset);
                if (major >= 2019)
                {
                    return format switch
                    {
                        2 => vertices[offset] / 255f,
                        3 => Math.Max((sbyte)vertices[offset] / 127f, -1f),
                        4 => BitConverter.ToUInt16(vertices, offset) / 65535f,
                        5 => Math.Max(BitConverter.ToInt16(vertices, offset) / 32767f, -1f),
                        _ => throw new NotSupportedException("Formato de vértice não suportado.")
                    };
                }
                if (major >= 2017)
                {
                    return format switch
                    {
                        2 or 3 => vertices[offset] / 255f,
                        4 => Math.Max((sbyte)vertices[offset] / 127f, -1f),
                        5 => BitConverter.ToUInt16(vertices, offset) / 65535f,
                        6 => Math.Max(BitConverter.ToInt16(vertices, offset) / 32767f, -1f),
                        _ => throw new NotSupportedException("Formato de vértice não suportado.")
                    };
                }
                return format is 2 or 3 ? vertices[offset] / 255f
                    : throw new NotSupportedException("Formato de vértice não suportado.");
            }

            float[]? ReadChannel(int index, int wanted)
            {
                if (index >= channels.Count)
                    return null;
                Channel c = channels[index];
                int dimension = Dimension(c);
                if (dimension < wanted)
                    return null;

                int size = FormatSize(c.Format);
                float[] result = new float[vertexCount * wanted];
                for (int v = 0; v < vertexCount; v++)
                {
                    int offset = streamOffset[c.Stream] + v * stride[c.Stream] + c.Offset;
                    if (offset + wanted * size > vertices.Length)
                        throw new InvalidDataException("Os dados do modelo estão incompletos.");
                    for (int k = 0; k < wanted; k++)
                        result[v * wanted + k] = Read(c.Format, offset + k * size);
                }
                return result;
            }

            MeshModel model = new MeshModel { Name = item.Name };
            model.Positions = ReadChannel(0, 3) ?? throw new NotSupportedException("O modelo não tem posições.");
            model.Normals = ReadChannel(1, 3);
            model.Uvs = ReadChannel(major >= 2018 ? 4 : 3, 2);

            for (int i = 0; i < model.Positions.Length; i += 3)
                model.Positions[i] = -model.Positions[i];
            if (model.Normals != null)
                for (int i = 0; i < model.Normals.Length; i += 3)
                    model.Normals[i] = -model.Normals[i];

            byte[] indexData = fields["m_IndexBuffer.Array"].AsByteArray;
            bool wide = !fields["m_IndexFormat"].IsDummy && fields["m_IndexFormat"].AsInt == 1;
            int indexSize = wide ? 4 : 2;

            foreach (AssetTypeValueField sub in fields["m_SubMeshes.Array"].Children)
            {
                long first = sub["firstByte"].AsUInt;
                int count = (int)sub["indexCount"].AsUInt;
                int topology = sub["topology"].IsDummy ? 0 : sub["topology"].AsInt;
                int baseVertex = sub["baseVertex"].IsDummy ? 0 : (int)sub["baseVertex"].AsUInt;
                if (first + (long)count * indexSize > indexData.Length)
                    throw new InvalidDataException("Os índices do modelo estão incompletos.");

                int Index(int i)
                {
                    int at = (int)first + i * indexSize;
                    int value = (wide ? (int)BitConverter.ToUInt32(indexData, at) : BitConverter.ToUInt16(indexData, at)) + baseVertex;
                    if (value < 0 || value >= vertexCount)
                        throw new InvalidDataException("O modelo tem um índice inválido.");
                    return value;
                }

                List<int> triangles = new List<int>(count);
                void Add(int a, int b, int c)
                {
                    // ordem invertida por causa do espelho no eixo X
                    triangles.Add(c);
                    triangles.Add(b);
                    triangles.Add(a);
                }

                if (topology == 0)
                {
                    for (int i = 0; i + 2 < count; i += 3)
                        Add(Index(i), Index(i + 1), Index(i + 2));
                }
                else if (topology == 1)
                {
                    for (int i = 0; i + 2 < count; i++)
                    {
                        int a = Index(i), b = Index(i + 1), c = Index(i + 2);
                        if (a == b || b == c || a == c)
                            continue;
                        if (i % 2 == 0) Add(a, b, c); else Add(b, a, c);
                    }
                }
                else if (topology == 2)
                {
                    for (int i = 0; i + 3 < count; i += 4)
                    {
                        Add(Index(i), Index(i + 1), Index(i + 2));
                        Add(Index(i), Index(i + 2), Index(i + 3));
                    }
                }
                model.SubMeshes.Add(triangles.ToArray());
            }

            if (model.TriangleCount == 0)
                throw new NotSupportedException("O modelo não tem triângulos.");
            return model;
        }
    }
}
