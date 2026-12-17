using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UABEAvalonia;

namespace UABEAndroid
{
    public class BundleEntry
    {
        public string Name { get; init; } = "";
        public long Offset { get; init; }
        public long Length { get; init; }
        public bool IsSerialized { get; set; }
        public byte[]? Replacement { get; set; }
        // preenchido apenas para recursos soltos, fora de um bundle
        public string? DiskPath { get; init; }
        // ficheiro acrescentado ao bundle nesta sessão
        public bool IsNew { get; init; }

        public long CurrentLength => Replacement?.LongLength ?? Length;
        public bool IsResource => Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                                  Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase);
    }

    public record AddedAsset(int ClassId, ushort MonoId);

    public class OpenAssetsFile
    {
        public string Name { get; }
        public AssetsFileInstance Instance { get; }
        public BundleEntry? Entry { get; }
        public string? UnityVersionOverride { get; set; }
        // alterações pendentes por Path ID; o ficheiro original nunca é modificado
        public Dictionary<long, byte[]> Changes { get; } = new Dictionary<long, byte[]>();
        // assets criados nesta sessão (os dados estão em Changes)
        public Dictionary<long, AddedAsset> Added { get; } = new Dictionary<long, AddedAsset>();

        // alterado desde a última vez que foi guardado
        public bool Dirty { get; set; }

        public OpenAssetsFile(string name, AssetsFileInstance instance, BundleEntry? entry)
        {
            Name = name;
            Instance = instance;
            Entry = entry;
        }
    }

    public class AssetItem
    {
        public OpenAssetsFile File { get; init; } = null!;
        public AssetContainer Container { get; set; } = null!;
        public string Name { get; set; } = "";
        public string TypeName { get; set; } = "";
        public bool IsModified => File.Changes.ContainsKey(Container.PathId);
    }

    public sealed partial class AssetSession : IDisposable
    {
        private readonly AssetsManager am = new AssetsManager();
        private readonly string directory;
        private readonly string classDataPath;
        private readonly List<Stream> streams = new List<Stream>();
        private BundleFileInstance? bundle;

        public List<BundleEntry> Entries { get; } = new List<BundleEntry>();
        public List<OpenAssetsFile> Files { get; } = new List<OpenAssetsFile>();
        public bool IsBundle => bundle != null;
        public string BundleName => bundle?.name ?? "";

        // espaço livre (em bytes) na pasta indicada; definido pela aplicação Android
        public static Func<string, long>? FreeSpace { get; set; }

        public bool HasUnsavedChanges { get; private set; }
        // muda a cada alteração, para as tabelas saberem quando se redesenhar
        public int Revision { get; private set; }

        public AssetSession(string directory, string classDataPath)
        {
            this.directory = directory;
            this.classDataPath = classDataPath;
            Directory.CreateDirectory(directory);
            am.LoadClassPackage(classDataPath);
        }

        private void Changed()
        {
            HasUnsavedChanges = true;
            Revision++;
        }

        public void EnsureSpace(long needed)
        {
            long? free = FreeSpace?.Invoke(directory);
            if (free != null && free < needed + 20 * 1024 * 1024)
            {
                throw new IOException($"Falta espaço livre no telemóvel: são precisos cerca de {needed / 1048576 + 20} MB " +
                                      $"e há {free / 1048576} MB.");
            }
        }

        private string NewTempPath() => Path.Combine(directory, Guid.NewGuid().ToString("N") + ".part");

        public void Open(IReadOnlyList<string> paths)
        {
            List<DetectedFileType> types = paths.Select(p => FileTypeDetector.DetectFileType(p)).ToList();

            int bundleIndex = types.IndexOf(DetectedFileType.BundleFile);
            if (bundleIndex >= 0)
            {
                if (paths.Count > 1)
                    throw new InvalidOperationException("Abre um bundle de cada vez.");

                OpenBundle(paths[bundleIndex]);
                return;
            }

            for (int i = 0; i < paths.Count; i++)
            {
                if (types[i] != DetectedFileType.AssetsFile)
                    continue;

                AssetsFileInstance inst = am.LoadAssetsFile(paths[i], false);
                Files.Add(new OpenAssetsFile(Path.GetFileName(paths[i]), inst, null));
            }

            foreach (string path in paths)
            {
                BundleEntry entry = new BundleEntry
                {
                    Name = Path.GetFileName(path),
                    Length = new FileInfo(path).Length,
                    DiskPath = path
                };
                if (entry.IsResource)
                    Entries.Add(entry);
            }

            if (Files.Count == 0)
            {
                throw new InvalidOperationException(Entries.Count > 0
                    ? "Um recurso solto não diz o que contém. Seleciona-o juntamente com o ficheiro .assets que o usa."
                    : "Não parece ser um ficheiro de assets nem um bundle.");
            }
        }

        private void OpenBundle(string path)
        {
            bundle = am.LoadBundleFile(path, false);

            if (bundle.file.DataIsCompressed)
            {
                // descomprimir para ficheiro poupa memória no telemóvel
                AssetBundleFile packed = bundle.file;
                EnsureSpace(packed.BlockAndDirInfo.BlockInfos.Sum(b => (long)b.DecompressedSize));
                FileStream unpackedStream = File.Open(NewTempPath(), FileMode.Create);
                streams.Add(unpackedStream);
                packed.Unpack(new AssetsFileWriter(unpackedStream));
                unpackedStream.Position = 0;

                AssetBundleFile unpacked = new AssetBundleFile();
                unpacked.Read(new AssetsFileReader(unpackedStream));
                packed.Close();
                bundle.file = unpacked;
                // a cópia comprimida já não é precisa
                if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar))
                    File.Delete(path);
            }

            foreach (var info in bundle.file.BlockAndDirInfo.DirectoryInfos)
            {
                Entries.Add(new BundleEntry
                {
                    Name = info.Name,
                    Offset = info.Offset,
                    Length = info.DecompressedSize,
                    IsSerialized = (info.Flags & 0x04) != 0
                });
            }
        }

        private void WriteEntry(BundleEntry entry, Stream output)
        {
            if (entry.Replacement != null)
                output.Write(entry.Replacement, 0, entry.Replacement.Length);
            else if (entry.DiskPath != null)
            {
                using FileStream input = File.OpenRead(entry.DiskPath);
                input.CopyTo(output);
            }
            else
                CopyRange(bundle!.file.DataReader.BaseStream, entry.Offset, entry.Length, output);
        }

        public void ExportEntry(BundleEntry entry, string path)
        {
            OpenAssetsFile? open = Files.FirstOrDefault(f => f.Entry == entry && f.Changes.Count > 0);
            if (open != null)
                SaveAssetsFile(open, path);
            else
            {
                using FileStream output = File.Create(path);
                WriteEntry(entry, output);
            }
        }

        public void ReplaceEntry(BundleEntry entry, byte[] data)
        {
            OpenAssetsFile? open = Files.FirstOrDefault(f => f.Entry == entry);
            if (open != null)
            {
                am.UnloadAssetsFile(open.Instance.path);
                Files.Remove(open);
            }

            entry.Replacement = data;
            Changed();
        }

        public BundleEntry AddEntry(string name, byte[] data)
        {
            if (bundle == null)
                throw new InvalidOperationException("Só é possível adicionar ficheiros a um bundle.");
            if (Entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Já existe um ficheiro chamado {name}.");

            using MemoryStream stream = new MemoryStream(data);
            BundleEntry entry = new BundleEntry
            {
                Name = name, IsNew = true, Replacement = data, Length = data.Length,
                IsSerialized = data.Length >= 0x40 && DetectType(stream) == DetectedFileType.AssetsFile
            };
            Entries.Add(entry);
            Changed();
            return entry;
        }

        public OpenAssetsFile? OpenEntry(BundleEntry entry)
        {
            OpenAssetsFile? existing = Files.FirstOrDefault(f => f.Entry == entry);
            if (existing != null)
                return existing;

            // para um ficheiro temporário em vez da memória
            EnsureSpace(entry.CurrentLength);
            FileStream stream = File.Open(NewTempPath(), FileMode.Create);
            WriteEntry(entry, stream);
            stream.Position = 0;
            if (stream.Length < 0x20 || DetectType(stream) != DetectedFileType.AssetsFile)
            {
                stream.Dispose();
                return null;
            }

            string memoryPath = Path.Combine(bundle!.path, entry.Name);
            AssetsFileInstance inst = am.LoadAssetsFile(stream, memoryPath, false);
            inst.parentBundle = bundle;

            OpenAssetsFile file = new OpenAssetsFile(entry.Name, inst, entry);
            Files.Add(file);
            return file;
        }

        private static DetectedFileType DetectType(Stream stream)
        {
            DetectedFileType type = FileTypeDetector.DetectFileType(new AssetsFileReader(stream), 0);
            stream.Position = 0;
            return type;
        }

        public string GetUnityVersion(OpenAssetsFile file)
        {
            if (file.UnityVersionOverride != null)
                return file.UnityVersionOverride;

            string version = file.Instance.file.Metadata.UnityVersion;
            if (version == "0.0.0" && file.Instance.parentBundle != null)
                version = file.Instance.parentBundle.file.Header.EngineVersion;
            return version;
        }

        public bool NeedsUnityVersion(OpenAssetsFile file)
        {
            return GetUnityVersion(file) == "0.0.0" && !file.Instance.file.Metadata.TypeTreeEnabled;
        }

        public List<AssetItem> ListAssets(OpenAssetsFile file, string? unityVersion)
        {
            if (unityVersion != null)
                file.UnityVersionOverride = unityVersion;
            am.LoadClassDatabaseFromPackage(GetUnityVersion(file));
            file.Instance.file.GenerateQuickLookup();

            List<AssetItem> items = new List<AssetItem>();
            foreach (AssetFileInfo info in file.Instance.file.AssetInfos)
            {
                AssetContainer container = new AssetContainer(info, file.Instance);
                if (file.Changes.TryGetValue(info.PathId, out byte[]? data))
                    container = WithData(container, data);

                AssetItem item = new AssetItem { File = file, Container = container };
                ReadName(item);
                items.Add(item);
            }

            foreach (var added in file.Added)
                items.Add(CreateAddedItem(file, added.Key));

            return items;
        }

        private AssetItem CreateAddedItem(OpenAssetsFile file, long pathId)
        {
            AddedAsset added = file.Added[pathId];
            byte[] data = file.Changes[pathId];
            AssetContainer container = new AssetContainer(new AssetsFileReader(new MemoryStream(data)), 0, pathId,
                                                          added.ClassId, added.MonoId, (uint)data.Length, file.Instance);
            AssetItem item = new AssetItem { File = file, Container = container };
            ReadName(item);
            return item;
        }

        // Atualiza um item que foi alterado através de outra instância (ex.: a lista do bundle).
        public void Sync(AssetItem item)
        {
            if (item.File.Changes.TryGetValue(item.Container.PathId, out byte[]? data))
            {
                item.Container = WithData(item.Container, data);
                ReadName(item);
            }
        }

        private static AssetContainer WithData(AssetContainer container, byte[] data)
        {
            AssetsFileReader reader = new AssetsFileReader(new MemoryStream(data));
            reader.BigEndian = container.FileReader!.BigEndian;
            return new AssetContainer(reader, 0, container.PathId, container.ClassId, container.MonoId,
                                      (uint)data.Length, container.FileInstance);
        }

        private void ReadName(AssetItem item)
        {
            AssetContainer cont = item.Container;
            item.TypeName = $"Tipo {cont.ClassId}";
            item.Name = "Sem nome";

            try
            {
                AssetTypeTemplateField template = GetTemplate(cont);
                item.TypeName = template.Type;

                AssetsFileReader reader = cont.FileReader!;
                reader.Position = cont.FilePosition;

                string name = "";
                if (template.Children.Count > 0 && template.Children[0].Name == "m_Name")
                {
                    name = reader.ReadCountStringInt32();
                }
                else if (item.TypeName == "GameObject")
                {
                    int count = reader.ReadInt32();
                    int componentSize = cont.FileInstance.file.Header.Version > 0x10 ? 0x0c : 0x10;
                    reader.Position += (long)count * componentSize + 0x04;
                    name = reader.ReadCountStringInt32();
                }
                else if (item.TypeName == "MonoBehaviour")
                {
                    reader.Position += 0x1c;
                    name = reader.ReadCountStringInt32();
                }

                if (name.Length > 0)
                    item.Name = name;
            }
            catch
            {
                // um asset ilegível continua listado e pode ser exportado em bruto
            }
        }

        private AssetTypeTemplateField GetTemplate(AssetContainer cont)
        {
            return am.GetTemplateBaseField(cont.FileInstance, cont.FileReader, cont.FilePosition,
                                           cont.ClassId, cont.MonoId, AssetReadFlags.None);
        }

        private static bool IsScript(AssetContainer cont) =>
            cont.ClassId == (int)AssetClassID.MonoBehaviour || cont.ClassId < 0;

        // Sem árvore de tipos, os campos de um MonoBehaviour exigem as DLL do jogo,
        // que esta versão ainda não carrega. Um dump incompleto estragaria o asset.
        public bool SupportsDump(AssetItem item)
        {
            return !IsScript(item.Container) || item.File.Instance.file.Metadata.TypeTreeEnabled;
        }

        private AssetTypeValueField ReadFields(AssetItem item)
        {
            AssetContainer cont = item.Container;
            RefTypeManager? refManager = null;
            if (IsScript(cont))
                refManager = am.GetRefTypeManager(cont.FileInstance);

            return GetTemplate(cont).MakeValue(cont.FileReader, cont.FilePosition, refManager);
        }

        public byte[] GetRawData(AssetItem item)
        {
            AssetContainer cont = item.Container;
            Stream stream = cont.FileReader!.BaseStream;
            stream.Position = cont.FilePosition;
            byte[] data = new byte[cont.Size];
            stream.ReadExactly(data);
            return data;
        }

        public void ExportRaw(AssetItem item, string path)
        {
            File.WriteAllBytes(path, GetRawData(item));
        }

        public void ExportDump(AssetItem item, string path, bool json)
        {
            AssetTypeValueField fields = ReadFields(item);
            using StreamWriter writer = new StreamWriter(path);
            if (json)
                new AssetImportExport().DumpJsonAsset(writer, fields);
            else
                new AssetImportExport().DumpTextAsset(writer, fields);
        }

        public byte[] GetText(AssetItem item)
        {
            return ReadFields(item)["m_Script"].AsByteArray;
        }

        public void ImportRaw(AssetItem item, string path)
        {
            Apply(item, File.ReadAllBytes(path));
        }

        public void ImportDump(AssetItem item, string path, bool json)
        {
            using StreamReader reader = new StreamReader(path);
            AssetImportExport importer = new AssetImportExport();
            string? error;
            byte[]? data = json
                ? importer.ImportJsonAsset(GetTemplate(item.Container), reader, out error)
                : importer.ImportTextAsset(reader, out error);

            if (data == null || data.Length == 0)
                throw new InvalidDataException("Não foi possível ler o dump: " + (error ?? "ficheiro vazio"));

            Apply(item, data);
        }

        public void ImportText(AssetItem item, string path)
        {
            AssetTypeValueField fields = ReadFields(item);
            fields["m_Script"].AsByteArray = ConvertText(File.ReadAllBytes(path), fields["m_Script"].AsByteArray);
            Apply(item, fields.WriteToByteArray());
        }

        // Adapta a codificação do ficheiro escolhido à do texto original (UTF-8, com ou sem BOM).
        public static byte[] ConvertText(byte[] data, byte[] original)
        {
            if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
            {
                // ficheiros UTF-16 (por exemplo do Bloco de Notas) passam a UTF-8, se o original não for UTF-16
                bool originalUtf16 = original.Length >= 2 &&
                    ((original[0] == 0xFF && original[1] == 0xFE) || (original[0] == 0xFE && original[1] == 0xFF));
                if (!originalUtf16)
                {
                    Encoding encoding = data[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
                    data = Encoding.UTF8.GetBytes(encoding.GetString(data, 2, data.Length - 2));
                }
            }

            bool hasBom = HasUtf8Bom(data), wantsBom = HasUtf8Bom(original);
            if (hasBom && !wantsBom && original.Length > 0)
                return data.Skip(3).ToArray();
            if (!hasBom && wantsBom)
                return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(data).ToArray();
            return data;
        }

        private static bool HasUtf8Bom(byte[] data) =>
            data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;

        private void Apply(AssetItem item, byte[] data)
        {
            item.File.Changes[item.Container.PathId] = data;
            item.File.Dirty = true;
            item.Container = WithData(item.Container, data);
            ReadName(item);
            Changed();
        }

        private static void WriteAssets(OpenAssetsFile file, AssetsFileWriter writer)
        {
            AssetsFile assets = file.Instance.file;
            List<AssetsReplacer> replacers = new List<AssetsReplacer>();
            foreach (AssetFileInfo info in assets.AssetInfos)
            {
                if (file.Changes.TryGetValue(info.PathId, out byte[]? data))
                {
                    AssetContainer cont = new AssetContainer(info, file.Instance);
                    replacers.Add(AssetImportExport.CreateAssetReplacer(cont, data));
                }
            }
            foreach (var added in file.Added)
            {
                replacers.Add(new AssetsReplacerFromMemory(added.Key, added.Value.ClassId, added.Value.MonoId,
                                                           file.Changes[added.Key]));
            }
            assets.Write(writer, 0, replacers);
        }

        public void SaveAssetsFile(OpenAssetsFile file, string path)
        {
            using (FileStream stream = File.Create(path))
            using (AssetsFileWriter writer = new AssetsFileWriter(stream))
            {
                WriteAssets(file, writer);
            }
            VerifyAssets(file, path);
        }

        // Reabre o que foi escrito e confirma que todos os assets estão lá e as alterações batem certo.
        private void VerifyAssets(OpenAssetsFile file, string path)
        {
            AssetsManager check = new AssetsManager();
            try
            {
                AssetsFileInstance written = check.LoadAssetsFile(path, false);
                VerifyAssets(file, written.file);
            }
            finally
            {
                check.UnloadAllAssetsFiles(true);
            }
        }

        private static void VerifyAssets(OpenAssetsFile file, AssetsFile written)
        {
            written.GenerateQuickLookup();
            int expected = file.Instance.file.AssetInfos.Count + file.Added.Count;
            if (written.AssetInfos.Count != expected)
                throw new InvalidDataException($"Verificação falhou: esperados {expected} assets, gravados {written.AssetInfos.Count}.");

            foreach (var change in file.Changes)
            {
                AssetFileInfo info = written.GetAssetInfo(change.Key)
                    ?? throw new InvalidDataException($"Verificação falhou: falta o asset {change.Key}.");
                byte[] data = new byte[info.ByteSize];
                Stream stream = written.Reader.BaseStream;
                stream.Position = info.AbsoluteByteStart;
                stream.ReadExactly(data);
                if (!data.AsSpan().SequenceEqual(change.Value))
                    throw new InvalidDataException($"Verificação falhou: o asset {change.Key} não foi gravado corretamente.");
            }
        }

        public void SaveBundle(string path, bool compress)
        {
            List<string> temporary = new List<string>();
            List<FileStream> opened = new List<FileStream>();
            string uncompressedPath = compress ? path + ".tmp" : path;
            long total = Entries.Sum(e => e.CurrentLength);
            // cópias temporárias dos ficheiros alterados, saída e verificação
            EnsureSpace(total * (compress ? 3 : 2));
            try
            {
                List<BundleReplacer> replacers = new List<BundleReplacer>();
                Dictionary<string, long> expected = new Dictionary<string, long>();
                foreach (BundleEntry entry in Entries)
                {
                    expected[entry.Name] = entry.CurrentLength;
                    OpenAssetsFile? open = Files.FirstOrDefault(f => f.Entry == entry && f.Changes.Count > 0);
                    if (open != null)
                    {
                        // os ficheiros alterados vão para disco, não para a memória
                        string part = NewTempPath();
                        temporary.Add(part);
                        SaveAssetsFile(open, part);
                        FileStream stream = File.OpenRead(part);
                        opened.Add(stream);
                        expected[entry.Name] = stream.Length;
                        replacers.Add(new BundleReplacerFromStream(entry.Name, entry.Name, true, stream, 0, stream.Length));
                    }
                    else if (entry.Replacement != null)
                    {
                        replacers.Add(new BundleReplacerFromMemory(entry.Name, entry.Name, entry.IsSerialized,
                                                                   entry.Replacement, -1));
                    }
                }

                using (FileStream stream = File.Create(uncompressedPath))
                using (AssetsFileWriter writer = new AssetsFileWriter(stream))
                {
                    bundle!.file.Write(writer, replacers);
                }

                if (compress)
                {
                    AssetBundleFile written = new AssetBundleFile();
                    written.Read(new AssetsFileReader(File.OpenRead(uncompressedPath)));
                    try
                    {
                        using FileStream stream = File.Create(path);
                        using AssetsFileWriter writer = new AssetsFileWriter(stream);
                        written.Pack(written.Reader, writer, AssetBundleCompressionType.LZ4, true, new NoProgress());
                    }
                    finally
                    {
                        written.Close();
                    }
                }

                VerifyBundle(path, expected);
            }
            finally
            {
                foreach (FileStream stream in opened)
                    stream.Dispose();
                foreach (string part in temporary)
                    File.Delete(part);
                if (compress)
                    File.Delete(uncompressedPath);
            }
        }

        private void VerifyBundle(string path, Dictionary<string, long> expected)
        {
            string copy = Path.Combine(directory, "verificacao");
            Directory.CreateDirectory(copy);
            using AssetSession check = new AssetSession(copy, classDataPath);
            check.Open(new[] { path });

            if (check.Entries.Count != expected.Count)
                throw new InvalidDataException("Verificação falhou: o número de ficheiros no bundle não coincide.");

            foreach (BundleEntry entry in check.Entries)
            {
                if (!expected.TryGetValue(entry.Name, out long length) || length != entry.Length)
                    throw new InvalidDataException($"Verificação falhou em {entry.Name}.");

                OpenAssetsFile? original = Files.FirstOrDefault(f => f.Entry?.Name == entry.Name && f.Changes.Count > 0);
                if (original != null)
                {
                    OpenAssetsFile written = check.OpenEntry(entry)
                        ?? throw new InvalidDataException($"Verificação falhou: {entry.Name} deixou de ser legível.");
                    VerifyAssets(original, written.Instance.file);
                }
            }
        }

        public void MarkSaved()
        {
            HasUnsavedChanges = false;
        }

        public void Dispose()
        {
            am.UnloadAllAssetsFiles(true);
            am.UnloadAllBundleFiles();
            foreach (Stream stream in streams)
                stream.Dispose();
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException)
            {
                // a cache é limpa no próximo arranque
            }
        }

        private class NoProgress : IAssetBundleCompressProgress
        {
            public void SetProgress(float progress) { }
        }
    }
}
