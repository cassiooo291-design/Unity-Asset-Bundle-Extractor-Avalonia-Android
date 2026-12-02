using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UABEAvalonia;
using AssetsTools.NET.Texture;
using Fmod5Sharp;
using Fmod5Sharp.FmodTypes;

namespace UABEAndroid
{
    // referência de um asset a um pedaço de um ficheiro .resS ou .resource
    public record ResourceRef(string FileName, long Offset, long Size);

    public record ResourceUse(AssetItem Item, ResourceRef Resource);

    public sealed partial class AssetSession
    {
        private static readonly string[] ResourceTypes =
        {
            "Texture2D", "Texture3D", "Texture2DArray", "Cubemap", "CubemapArray", "AudioClip", "VideoClip", "Mesh"
        };

        // Lê os campos sem desdobrar os blocos grandes (pixéis, fontes, malhas) byte a byte.
        private AssetTypeValueField ReadMediaFields(AssetItem item)
        {
            AssetContainer cont = item.Container;
            AssetTypeTemplateField template = GetTemplate(cont);
            foreach (AssetTypeTemplateField child in template.Children)
            {
                if (child.Name == "image data")
                    child.ValueType = AssetValueType.ByteArray;
                else if ((child.Name == "m_PlatformBlob" || child.Name == "m_FontData" || child.Name == "m_IndexBuffer") &&
                         child.Children.Count > 0)
                    child.Children[0].ValueType = AssetValueType.ByteArray;
                else if (child.Name == "m_VertexData")
                {
                    foreach (AssetTypeTemplateField data in child.Children.Where(c => c.Name == "m_DataSize"))
                        data.ValueType = AssetValueType.ByteArray;
                }
            }
            RefTypeManager? refManager = IsScript(cont) ? am.GetRefTypeManager(cont.FileInstance) : null;
            return template.MakeValue(cont.FileReader, cont.FilePosition, refManager);
        }

        private static ResourceRef? FindResource(AssetTypeValueField fields, string typeName)
        {
            string holderName = typeName switch
            {
                "AudioClip" => "m_Resource",
                "VideoClip" => "m_ExternalResources",
                _ => "m_StreamData"
            };

            AssetTypeValueField holder = fields[holderName];
            if (holder.IsDummy)
                return null;

            bool streamData = holderName == "m_StreamData";
            string source = holder[streamData ? "path" : "m_Source"].AsString;
            long offset = (long)holder[streamData ? "offset" : "m_Offset"].AsULong;
            long size = (long)holder[streamData ? "size" : "m_Size"].AsULong;

            if (string.IsNullOrEmpty(source) || size <= 0)
                return null;

            return new ResourceRef(Path.GetFileName(source), offset, size);
        }

        // Percorre os ficheiros de assets à procura de quem usa este recurso.
        public List<ResourceUse> FindResourceUses(BundleEntry resource, out int unreadable)
        {
            unreadable = 0;
            List<OpenAssetsFile> assetFiles = AllAssetsFiles();

            List<ResourceUse> uses = new List<ResourceUse>();
            foreach (OpenAssetsFile file in assetFiles)
            {
                if (NeedsUnityVersion(file))
                {
                    unreadable++;
                    continue;
                }

                foreach (AssetItem item in ListAssets(file, null))
                {
                    if (!ResourceTypes.Contains(item.TypeName))
                        continue;

                    try
                    {
                        ResourceRef? found = FindResource(ReadMediaFields(item), item.TypeName);
                        if (found != null && string.Equals(found.FileName, resource.Name, StringComparison.OrdinalIgnoreCase))
                            uses.Add(new ResourceUse(item, found));
                    }
                    catch
                    {
                        unreadable++;
                    }
                }
            }

            return uses.OrderBy(u => u.Resource.Offset).ToList();
        }

        private static void CopyRange(Stream input, long offset, long length, Stream output)
        {
            input.Position = offset;
            byte[] buffer = new byte[81920];
            long left = length;
            while (left > 0)
            {
                int read = input.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                if (read <= 0)
                    throw new EndOfStreamException("O ficheiro termina antes do esperado.");
                output.Write(buffer, 0, read);
                left -= read;
            }
        }

        private void CopyResource(OpenAssetsFile file, ResourceRef resource, Stream output)
        {
            BundleEntry? entry = Entries.FirstOrDefault(e =>
                string.Equals(e.Name, resource.FileName, StringComparison.OrdinalIgnoreCase) &&
                (e.DiskPath != null) == (file.Instance.parentBundle == null));

            if (entry == null)
                throw new FileNotFoundException($"Falta o recurso {resource.FileName}. Abre-o juntamente com o ficheiro de assets.");

            if (resource.Offset < 0 || resource.Offset + resource.Size > entry.CurrentLength)
                throw new InvalidDataException($"A referência ultrapassa o tamanho de {entry.Name}.");

            if (entry.Replacement != null)
            {
                output.Write(entry.Replacement, (int)resource.Offset, (int)resource.Size);
            }
            else if (entry.DiskPath != null)
            {
                using FileStream input = File.OpenRead(entry.DiskPath);
                CopyRange(input, resource.Offset, resource.Size, output);
            }
            else
            {
                CopyRange(bundle!.file.DataReader.BaseStream, entry.Offset + resource.Offset, resource.Size, output);
            }
        }

        private byte[] ReadResource(OpenAssetsFile file, ResourceRef resource)
        {
            if (resource.Size > int.MaxValue / 2)
                throw new InvalidOperationException("O recurso é demasiado grande para abrir no telemóvel.");

            using MemoryStream output = new MemoryStream((int)resource.Size);
            CopyResource(file, resource, output);
            return output.ToArray();
        }

        public void ExportResource(ResourceUse use, string path)
        {
            using FileStream output = File.Create(path);
            CopyResource(use.Item.File, use.Resource, output);
        }

        // ---------- imagens ----------

        public PixelImage DecodeTexture(AssetItem item, out string description)
        {
            AssetTypeValueField fields = ReadMediaFields(item);
            int width = fields["m_Width"].AsInt;
            int height = fields["m_Height"].AsInt;
            TextureFormat format = (TextureFormat)fields["m_TextureFormat"].AsInt;
            description = $"{width} × {height} · {format}";

            if (width <= 0 || height <= 0)
                throw new InvalidDataException("A textura tem tamanho zero.");
            if ((long)width * height > 8192L * 8192L)
                throw new InvalidOperationException("A textura é demasiado grande para o telemóvel.");
            if (format.ToString().Contains("Crunched"))
                throw new NotSupportedException($"O formato {format} (Crunch) ainda não é suportado.");
            ThrowIfSwitch(item, fields);

            ResourceRef? resource = FindResource(fields, item.TypeName);
            byte[] data = resource != null ? ReadResource(item.File, resource) : fields["image data"].AsByteArray;

            byte[] pixels = DecodePixels(data, format, width, height);
            // BGRA -> RGBA; o Unity guarda as linhas de baixo para cima
            byte[] rgba = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                int source = y * width * 4, target = (height - 1 - y) * width * 4;
                for (int x = 0; x < width * 4; x += 4)
                {
                    rgba[target + x] = pixels[source + x + 2];
                    rgba[target + x + 1] = pixels[source + x + 1];
                    rgba[target + x + 2] = pixels[source + x];
                    rgba[target + x + 3] = pixels[source + x + 3];
                }
            }
            return new PixelImage(width, height, rgba);
        }

        private static void ThrowIfSwitch(AssetItem item, AssetTypeValueField fields)
        {
            AssetTypeValueField blob = fields["m_PlatformBlob"];
            if (item.File.Instance.file.Metadata.TargetPlatform == 38 && !blob.IsDummy && blob["Array"].AsByteArray.Length > 0)
                throw new NotSupportedException("As texturas da Nintendo Switch ainda não são suportadas.");
        }

        // devolve pixéis BGRA
        internal static byte[] DecodePixels(byte[] data, TextureFormat format, int width, int height)
        {
            int count = width * height;
            int bytesPerPixel = format switch
            {
                TextureFormat.Alpha8 or TextureFormat.R8 => 1,
                TextureFormat.RGB565 or TextureFormat.RGBA4444 or TextureFormat.ARGB4444 => 2,
                TextureFormat.RGB24 => 3,
                TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 => 4,
                _ => 0
            };

            if (bytesPerPixel == 0)
            {
                byte[]? decoded = TextureFile.DecodeManaged(data, format, width, height);
                if (decoded == null || decoded.Length < count * 4)
                    throw new NotSupportedException($"Não foi possível descodificar o formato {format}.");
                return decoded;
            }

            if (data.Length < (long)count * bytesPerPixel)
                throw new InvalidDataException("Os dados da imagem estão incompletos.");

            byte[] result = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                int s = i * bytesPerPixel;
                byte r = 0, g = 0, b = 0, a = 255;
                switch (format)
                {
                    case TextureFormat.Alpha8:
                        r = g = b = 255; a = data[s];
                        break;
                    case TextureFormat.R8:
                        r = data[s];
                        break;
                    case TextureFormat.RGB565:
                    {
                        int v = data[s] | (data[s + 1] << 8);
                        r = (byte)(((v >> 11) & 31) * 255 / 31);
                        g = (byte)(((v >> 5) & 63) * 255 / 63);
                        b = (byte)((v & 31) * 255 / 31);
                        break;
                    }
                    case TextureFormat.RGBA4444:
                    case TextureFormat.ARGB4444:
                    {
                        int v = data[s] | (data[s + 1] << 8);
                        byte n3 = (byte)(((v >> 12) & 15) * 17), n2 = (byte)(((v >> 8) & 15) * 17);
                        byte n1 = (byte)(((v >> 4) & 15) * 17), n0 = (byte)((v & 15) * 17);
                        if (format == TextureFormat.RGBA4444) { r = n3; g = n2; b = n1; a = n0; }
                        else { a = n3; r = n2; g = n1; b = n0; }
                        break;
                    }
                    case TextureFormat.RGB24:
                        r = data[s]; g = data[s + 1]; b = data[s + 2];
                        break;
                    case TextureFormat.RGBA32:
                        r = data[s]; g = data[s + 1]; b = data[s + 2]; a = data[s + 3];
                        break;
                    case TextureFormat.ARGB32:
                        a = data[s]; r = data[s + 1]; g = data[s + 2]; b = data[s + 3];
                        break;
                    case TextureFormat.BGRA32:
                        b = data[s]; g = data[s + 1]; r = data[s + 2]; a = data[s + 3];
                        break;
                }
                result[i * 4] = b;
                result[i * 4 + 1] = g;
                result[i * 4 + 2] = r;
                result[i * 4 + 3] = a;
            }
            return result;
        }

        // ---------- exportação convertida ----------

        // Escreve o formato mais útil para o tipo e devolve a extensão usada.
        public string ExportConverted(AssetItem item, string path)
        {
            switch (item.TypeName)
            {
                case "Texture2D":
                    DecodeTexture(item, out _).SavePng(path);
                    return "png";
                case "AudioClip":
                    return ExportAudio(item, path);
                case "VideoClip":
                {
                    AssetTypeValueField fields = ReadMediaFields(item);
                    ResourceRef resource = FindResource(fields, item.TypeName)
                        ?? throw new InvalidDataException("Este vídeo não tem dados num recurso.");
                    using FileStream output = File.Create(path);
                    CopyResource(item.File, resource, output);
                    AssetTypeValueField original = fields["m_OriginalPath"];
                    string extension = original.IsDummy ? "" : Path.GetExtension(original.AsString).TrimStart('.');
                    return extension.Length > 0 ? extension : "bin";
                }
                case "TextAsset":
                    File.WriteAllBytes(path, GetText(item));
                    return "txt";
                case "Font":
                {
                    byte[] font = GetFont(item);
                    File.WriteAllBytes(path, font);
                    return font.Length > 4 && font[0] == 'O' && font[1] == 'T' && font[2] == 'T' && font[3] == 'O' ? "otf" : "ttf";
                }
                case "Mesh":
                    ReadMesh(item).SaveGlb(path);
                    return "glb";
                default:
                    ExportRaw(item, path);
                    return "dat";
            }
        }

        private string ExportAudio(AssetItem item, string path)
        {
            ResourceRef resource = FindResource(ReadMediaFields(item), item.TypeName)
                ?? throw new InvalidDataException("Este áudio não tem dados num recurso.");
            byte[] data = ReadResource(item.File, resource);

            try
            {
                if (FsbLoader.TryLoadFsbFromByteArray(data, out var bank) && bank!.Samples.Count > 0 &&
                    bank.Samples[0].RebuildAsStandardFileFormat(out var sound, out var extension))
                {
                    byte[] result = sound!;
                    string type = extension!.ToLowerInvariant();
                    if (type == "wav")
                        FixWav(ref result);
                    File.WriteAllBytes(path, result);
                    return type;
                }
            }
            catch (Exception)
            {
                // formato não convertível: guarda o banco FMOD original
            }

            File.WriteAllBytes(path, data);
            return "fsb";
        }

        // O Fmod5Sharp gera um cabeçalho WAV com 2 bytes a mais (correção do UABEA).
        private static void FixWav(ref byte[] wav)
        {
            int length = wav.Length;
            for (int i = 36; i < length - 2; i++)
                wav[i] = wav[i + 2];
            Array.Resize(ref wav, length - 2);
            BitConverter.GetBytes(wav.Length - 8).CopyTo(wav, 4);
            BitConverter.GetBytes(16).CopyTo(wav, 16);
            BitConverter.GetBytes(wav.Length - 44).CopyTo(wav, 40);
        }
    }
}
