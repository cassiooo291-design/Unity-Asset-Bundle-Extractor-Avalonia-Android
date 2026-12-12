using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using UABEAvalonia;

namespace UABEAndroid
{
    public record TextureDetails(int Width, int Height, TextureFormat Format, int MipCount);

    // Substituir com conversão, duplicar, adicionar e pesquisar.
    public sealed partial class AssetSession
    {
        public TextureDetails GetTextureDetails(AssetItem item)
        {
            AssetTypeValueField fields = ReadMediaFields(item);
            return new TextureDetails(fields["m_Width"].AsInt, fields["m_Height"].AsInt,
                                      (TextureFormat)fields["m_TextureFormat"].AsInt, ReadMipCount(fields));
        }

        private static int ReadMipCount(AssetTypeValueField fields)
        {
            AssetTypeValueField count = fields["m_MipCount"];
            if (!count.IsDummy)
                return count.AsInt;
            AssetTypeValueField old = fields["m_MipMap"];
            return !old.IsDummy && old.AsBool ? 2 : 1;
        }

        private static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

        // formato a propor ao converter uma imagem para uma textura deste formato
        public static TextureFormat SuggestFormat(TextureFormat current)
        {
            TextureFormat plain = current switch
            {
                TextureFormat.DXT1Crunched => TextureFormat.DXT1,
                TextureFormat.DXT5Crunched => TextureFormat.DXT5,
                TextureFormat.ETC_RGB4Crunched => TextureFormat.ETC_RGB4,
                TextureFormat.ETC2_RGBA8Crunched => TextureFormat.ETC2_RGBA8,
                _ => current
            };
            return TextureEncoder.CanEncode(plain) ? plain : TextureFormat.RGBA32;
        }

        public static bool HasAlpha(TextureFormat format)
        {
            if (format is TextureFormat.R8 or TextureFormat.BC4 or TextureFormat.BC5 or TextureFormat.RGB565 or
                          TextureFormat.RGB24 or TextureFormat.DXT1 or TextureFormat.ETC_RGB4 or TextureFormat.ETC2_RGB4)
                return false;
            return true;
        }

        // Converte uma imagem normal para o formato pedido e guarda-a dentro do asset.
        public void ReplaceTexture(AssetItem item, PixelImage image, TextureFormat format)
        {
            if (item.TypeName != "Texture2D")
                throw new NotSupportedException("Só é possível converter imagens para Texture2D.");

            AssetTypeValueField fields = ReadMediaFields(item);
            ThrowIfSwitch(item, fields);
            if (!fields["m_ImageCount"].IsDummy && fields["m_ImageCount"].AsInt > 1)
                throw new NotSupportedException("Texturas com várias imagens ainda não são suportadas.");

            if (format is TextureFormat.PVRTC_RGB2 or TextureFormat.PVRTC_RGB4 or
                          TextureFormat.PVRTC_RGBA2 or TextureFormat.PVRTC_RGBA4)
                throw new NotSupportedException("Não é possível criar PVRTC. Escolhe RGBA32.");

            int mips = 1;
            if (ReadMipCount(fields) > 1 && IsPowerOfTwo(image.Width) && IsPowerOfTwo(image.Height))
                mips = (int)Math.Log2(Math.Max(image.Width, image.Height)) + 1;

            byte[] data = TextureEncoder.Encode(image.FlipVertically(), format, mips);

            fields["m_Width"].AsInt = image.Width;
            fields["m_Height"].AsInt = image.Height;
            fields["m_TextureFormat"].AsInt = (int)format;
            fields["m_CompleteImageSize"].AsInt = data.Length;
            if (!fields["m_MipCount"].IsDummy)
                fields["m_MipCount"].AsInt = mips;
            else if (!fields["m_MipMap"].IsDummy)
                fields["m_MipMap"].AsBool = mips > 1;

            AssetTypeValueField stream = fields["m_StreamData"];
            if (!stream.IsDummy)
            {
                stream["offset"].AsInt = 0;
                stream["size"].AsInt = 0;
                stream["path"].AsString = "";
            }
            fields["image data"].AsByteArray = data;
            Apply(item, fields.WriteToByteArray());
        }

        public byte[] GetFont(AssetItem item)
        {
            byte[] data = ReadMediaFields(item)["m_FontData.Array"].AsByteArray;
            if (data.Length == 0)
                throw new InvalidDataException("Esta fonte não tem dados TTF/OTF.");
            return data;
        }

        public void ReplaceFont(AssetItem item, string path)
        {
            byte[] font = File.ReadAllBytes(path);
            bool valid = font.Length > 4 &&
                         (Encoding.ASCII.GetString(font, 0, 4) is "OTTO" or "true" or "ttcf" ||
                          (font[0] == 0 && font[1] == 1 && font[2] == 0 && font[3] == 0));
            if (!valid)
                throw new InvalidDataException("Este ficheiro não é uma fonte TTF ou OTF.");

            AssetTypeValueField fields = ReadMediaFields(item);
            fields["m_FontData.Array"].AsByteArray = font;
            Apply(item, fields.WriteToByteArray());
        }

        internal static long NextPathId(OpenAssetsFile file)
        {
            HashSet<long> used = new HashSet<long>(file.Instance.file.AssetInfos.Select(i => i.PathId));
            used.UnionWith(file.Added.Keys);
            long id = Math.Max(0, used.Count > 0 ? used.Max() : 0);
            if (id < long.MaxValue - 1)
                return id + 1;

            Random random = new Random();
            do
            {
                id = random.NextInt64(1, long.MaxValue);
            } while (used.Contains(id));
            return id;
        }

        // yamal -> yamal1; se já existir, yamal2...
        public static string NextName(string name, IEnumerable<string> existing)
        {
            HashSet<string> used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            string stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (stem.Length == 0 || !used.Contains(stem))
                stem = name;
            int number = 1;
            while (used.Contains(stem + number))
                number++;
            return stem + number;
        }

        // Cria uma cópia do asset com novo Path ID e novo nome.
        public AssetItem Duplicate(AssetItem source, string newName, out bool registered)
        {
            AssetItem copy = CreateCopy(source, newName);
            registered = Register(source.File, source.Container.PathId, copy.Container.PathId, source.Name, newName);
            return copy;
        }

        // Adiciona um asset novo, usando outro do mesmo tipo como modelo; "fill" põe-lhe o conteúdo novo.
        public AssetItem Add(AssetItem template, string name, Action<AssetItem> fill, out bool registered)
        {
            bool wasDirty = template.File.Dirty, hadChanges = HasUnsavedChanges;
            AssetItem item = CreateCopy(template, name);
            try
            {
                fill(item);
            }
            catch
            {
                // a conversão falhou: não fica nada a meio
                template.File.Added.Remove(item.Container.PathId);
                template.File.Changes.Remove(item.Container.PathId);
                template.File.Dirty = wasDirty;
                HasUnsavedChanges = hadChanges;
                Revision++;
                throw;
            }
            // o caminho novo usa só o nome escolhido, na mesma pasta do modelo
            registered = Register(template.File, template.Container.PathId, item.Container.PathId, null, name);
            return item;
        }

        private AssetItem CreateCopy(AssetItem source, string newName)
        {
            OpenAssetsFile file = source.File;
            byte[] data = Rename(source, newName);
            long id = NextPathId(file);
            file.Added[id] = new AddedAsset(source.Container.ClassId, source.Container.MonoId);
            file.Changes[id] = data;
            file.Dirty = true;
            Changed();
            return CreateAddedItem(file, id);
        }

        private byte[] Rename(AssetItem item, string newName)
        {
            if (!SupportsDump(item))
                return RenameScriptData(GetRawData(item), newName, item.Container.FileReader!.BigEndian);

            AssetTypeValueField fields = ReadMediaFields(item);
            AssetTypeValueField name = fields["m_Name"];
            // alguns tipos não têm nome: são copiados tal como estão
            if (name.IsDummy || newName.Length == 0)
                return GetRawData(item);

            name.AsString = newName;
            return fields.WriteToByteArray();
        }

        // MonoBehaviour sem árvore de tipos: troca só o texto do nome e preserva os restantes bytes.
        private static byte[] RenameScriptData(byte[] data, string newName, bool bigEndian)
        {
            const int position = 0x1c;
            if (data.Length < position + 4 || bigEndian)
                return data;
            int length = BitConverter.ToInt32(data, position);
            int end = position + 4 + (length + 3 & ~3);
            if (length < 0 || end > data.Length)
                return data;

            byte[] text = Encoding.UTF8.GetBytes(newName);
            using MemoryStream output = new MemoryStream();
            output.Write(data, 0, position);
            output.Write(BitConverter.GetBytes(text.Length));
            output.Write(text);
            output.Write(new byte[(4 - text.Length % 4) % 4]);
            output.Write(data, end, data.Length - end);
            return output.ToArray();
        }

        // Regista a cópia na lista interna do AssetBundle (m_Container), para o jogo a poder carregar pelo nome.
        private bool Register(OpenAssetsFile file, long sourceId, long newId, string? oldName, string newName,
                              Dictionary<long, long>? map = null)
        {
            AssetItem? list = ListAssets(file, null).FirstOrDefault(i => i.Container.ClassId == (int)AssetClassID.AssetBundle);
            if (list == null || !SupportsDump(list))
                return false;

            AssetTypeValueField fields = ReadFields(list);
            AssetTypeValueField container = fields["m_Container.Array"];
            if (container.IsDummy)
                return false;

            int index = container.Children.FindIndex(e => e["second.asset.m_FileID"].AsInt == 0 &&
                                                          e["second.asset.m_PathID"].AsLong == sourceId);

            // o modelo não está na lista (por exemplo, uma textura que só é usada por um material):
            // usa a entrada de outro asset do mesmo tipo como molde, para o jogo a poder carregar pelo nome
            bool borrowed = false;
            if (index < 0)
            {
                List<AssetItem> all = ListAssets(file, null);
                AssetItem? model = all.FirstOrDefault(i => i.Container.PathId == sourceId);
                if (model == null)
                    return false;
                HashSet<long> sameType = new HashSet<long>(all
                    .Where(i => i.Container.ClassId == model.Container.ClassId && i.Container.MonoId == model.Container.MonoId)
                    .Select(i => i.Container.PathId));
                index = container.Children.FindIndex(e => e["second.asset.m_FileID"].AsInt == 0 &&
                                                          sameType.Contains(e["second.asset.m_PathID"].AsLong));
                if (index < 0)
                    return false;
                borrowed = true;
            }

            // uma segunda leitura dá objetos independentes para copiar
            AssetTypeValueField other = ReadFields(list);
            AssetTypeValueField entry = other["m_Container.Array"].Children[index];
            entry["first"].AsString = NewContainerPath(entry["first"].AsString, borrowed ? null : oldName, newName,
                container.Children.Select(e => e["first"].AsString));
            entry["second.asset.m_PathID"].AsLong = newId;

            AssetTypeValueField preload = fields["m_PreloadTable.Array"];
            AssetTypeValueField otherPreload = other["m_PreloadTable.Array"];
            int start = entry["second.preloadIndex"].AsInt;
            int size = entry["second.preloadSize"].AsInt;
            if (borrowed && size > 1)
            {
                // do molde só interessa o próprio asset, não as dependências dele
                size = 1;
                entry["second.preloadSize"].AsInt = 1;
            }
            if (!preload.IsDummy && start >= 0 && size > 0 && start + size <= otherPreload.Children.Count)
            {
                entry["second.preloadIndex"].AsInt = preload.Children.Count;
                for (int i = start; i < start + size; i++)
                {
                    AssetTypeValueField pointer = otherPreload.Children[i];
                    if (pointer["m_FileID"].AsInt == 0)
                    {
                        long target = pointer["m_PathID"].AsLong;
                        if (borrowed || target == sourceId)
                            pointer["m_PathID"].AsLong = newId;
                        else if (map != null && map.TryGetValue(target, out long mapped))
                            pointer["m_PathID"].AsLong = mapped;
                    }
                    preload.Children.Add(pointer);
                }
            }

            // a lista do Unity está ordenada pelo caminho
            string path = entry["first"].AsString;
            int insert = container.Children.FindIndex(e => string.CompareOrdinal(e["first"].AsString, path) > 0);
            container.Children.Insert(insert < 0 ? container.Children.Count : insert, entry);

            Apply(list, fields.WriteToByteArray());
            return true;
        }

        private static string NewContainerPath(string path, string? oldName, string newName, IEnumerable<string> existing)
        {
            int slash = path.LastIndexOf('/');
            string folder = path.Substring(0, slash + 1);
            string file = path.Substring(slash + 1);
            string extension = Path.GetExtension(file);
            string stem = file.Substring(0, file.Length - extension.Length);

            string next = oldName == null || string.Equals(stem, oldName, StringComparison.OrdinalIgnoreCase)
                ? newName : stem + "_" + newName;
            if (stem == stem.ToLowerInvariant())
                next = next.ToLowerInvariant();

            HashSet<string> used = new HashSet<string>(existing);
            string result = folder + next + extension;
            for (int n = 2; used.Contains(result); n++)
                result = folder + next + "_" + n + extension;
            return result;
        }

        // ---------- pesquisa no conteúdo ----------

        // Procura um texto no nome e nos bytes de todos os assets (sem distinguir maiúsculas).
        public List<AssetItem> SearchContent(string text, out int skipped)
        {
            skipped = 0;
            byte[] wanted = Lower(Encoding.UTF8.GetBytes(text));
            List<AssetItem> found = new List<AssetItem>();
            if (wanted.Length == 0)
                return found;

            List<OpenAssetsFile> files = AllAssetsFiles();
            foreach (OpenAssetsFile file in files)
            {
                if (NeedsUnityVersion(file))
                {
                    skipped++;
                    continue;
                }
                foreach (AssetItem item in ListAssets(file, null))
                {
                    if (item.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                        (item.Container.Size < 32 * 1024 * 1024 &&
                         Lower(GetRawData(item)).AsSpan().IndexOf(wanted) >= 0))
                        found.Add(item);
                }
            }
            return found;
        }

        private static byte[] Lower(byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
                if (data[i] >= 'A' && data[i] <= 'Z')
                    data[i] += 32;
            return data;
        }

        private List<OpenAssetsFile> AllAssetsFiles()
        {
            if (!IsBundle)
                return Files.ToList();

            List<OpenAssetsFile> files = new List<OpenAssetsFile>();
            foreach (BundleEntry entry in Entries.Where(e => e.IsSerialized))
            {
                OpenAssetsFile? file = OpenEntry(entry);
                if (file != null)
                    files.Add(file);
            }
            return files;
        }
    }
}
