using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        public long CurrentLength => Replacement?.LongLength ?? Length;
        public bool IsResource => Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                                  Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase);
    }

    public class OpenAssetsFile
    {
        public string Name { get; }
        public AssetsFileInstance Instance { get; }
        public BundleEntry? Entry { get; }
        public string? UnityVersionOverride { get; set; }
        // alterações pendentes por Path ID; o ficheiro original nunca é modificado
        public Dictionary<long, byte[]> Changes { get; } = new Dictionary<long, byte[]>();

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
        private BundleFileInstance? bundle;

        public List<BundleEntry> Entries { get; } = new List<BundleEntry>();
        public List<OpenAssetsFile> Files { get; } = new List<OpenAssetsFile>();
        public bool IsBundle => bundle != null;
        public string BundleName => bundle?.name ?? "";

        public bool HasUnsavedChanges { get; private set; }
        // muda a cada alteração, para as tabelas saberem quando se redesenhar
        public int Revision { get; private set; }

        public AssetSession(string directory)
        {
            this.directory = directory;
            am.LoadClassPackage(App.ClassDataPath);
        }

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
                FileStream unpackedStream = File.Open(Path.Combine(directory, "unpacked.bundle"), FileMode.Create);
                packed.Unpack(new AssetsFileWriter(unpackedStream));
                unpackedStream.Position = 0;

                AssetBundleFile unpacked = new AssetBundleFile();
                unpacked.Read(new AssetsFileReader(unpackedStream));
                packed.Close();
                bundle.file = unpacked;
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

        private byte[] ReadEntry(BundleEntry entry)
        {
            if (entry.Replacement != null)
                return entry.Replacement;

            if (entry.Length > int.MaxValue)
                throw new InvalidOperationException("Este ficheiro é demasiado grande.");

            Stream stream = bundle!.file.DataReader.BaseStream;
            stream.Position = entry.Offset;
            byte[] data = new byte[entry.Length];
            stream.ReadExactly(data);
            return data;
        }

        public void ExportEntry(BundleEntry entry, string path)
        {
            OpenAssetsFile? open = Files.FirstOrDefault(f => f.Entry == entry && f.Changes.Count > 0);
            if (open != null)
                File.WriteAllBytes(path, BuildAssetsData(open));
            else if (entry.Replacement != null)
                File.WriteAllBytes(path, entry.Replacement);
            else if (entry.DiskPath != null)
                File.Copy(entry.DiskPath, path, true);
            else
            {
                using FileStream output = File.Create(path);
                CopyRange(bundle!.file.DataReader.BaseStream, entry.Offset, entry.Length, output);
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
            HasUnsavedChanges = true;
            Revision++;
        }

        public OpenAssetsFile? OpenEntry(BundleEntry entry)
        {
            OpenAssetsFile? existing = Files.FirstOrDefault(f => f.Entry == entry);
            if (existing != null)
                return existing;

            MemoryStream stream = new MemoryStream(ReadEntry(entry));
            if (DetectType(stream) != DetectedFileType.AssetsFile)
                return null;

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
            return items;
        }

        private static AssetContainer WithData(AssetContainer container, byte[] data)
        {
            AssetsFileReader reader = new AssetsFileReader(new MemoryStream(data));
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

        // Sem árvore de tipos, os campos de um MonoBehaviour exigem as DLL do jogo,
        // que esta versão ainda não carrega. Um dump incompleto estragaria o asset.
        public bool SupportsDump(AssetItem item)
        {
            bool isScript = item.Container.ClassId == (int)AssetClassID.MonoBehaviour || item.Container.ClassId < 0;
            return !isScript || item.File.Instance.file.Metadata.TypeTreeEnabled;
        }

        private AssetTypeValueField ReadFields(AssetItem item)
        {
            AssetContainer cont = item.Container;
            RefTypeManager? refManager = null;
            if (cont.ClassId == (int)AssetClassID.MonoBehaviour || cont.ClassId < 0)
                refManager = am.GetRefTypeManager(cont.FileInstance);

            return GetTemplate(cont).MakeValue(cont.FileReader, cont.FilePosition, refManager);
        }

        public void ExportRaw(AssetItem item, string path)
        {
            using FileStream stream = File.Create(path);
            AssetContainer cont = item.Container;
            new AssetImportExport().DumpRawAsset(stream, cont.FileReader!, cont.FilePosition, cont.Size);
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
            fields["m_Script"].AsByteArray = File.ReadAllBytes(path);
            Apply(item, fields.WriteToByteArray());
        }

        private void Apply(AssetItem item, byte[] data)
        {
            item.File.Changes[item.Container.PathId] = data;
            item.Container = WithData(item.Container, data);
            ReadName(item);
            HasUnsavedChanges = true;
            Revision++;
        }

        private static byte[] BuildAssetsData(OpenAssetsFile file)
        {
            using MemoryStream stream = new MemoryStream();
            WriteAssets(file, new AssetsFileWriter(stream));
            return stream.ToArray();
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
            assets.Write(writer, 0, replacers);
        }

        public void SaveAssetsFile(OpenAssetsFile file, string path)
        {
            using FileStream stream = File.Create(path);
            using AssetsFileWriter writer = new AssetsFileWriter(stream);
            WriteAssets(file, writer);
        }

        public void SaveBundle(string path, bool compress)
        {
            List<BundleReplacer> replacers = new List<BundleReplacer>();
            foreach (BundleEntry entry in Entries)
            {
                OpenAssetsFile? open = Files.FirstOrDefault(f => f.Entry == entry && f.Changes.Count > 0);
                byte[]? data = open != null ? BuildAssetsData(open) : entry.Replacement;
                if (data != null)
                    replacers.Add(new BundleReplacerFromMemory(entry.Name, entry.Name, entry.IsSerialized, data, -1));
            }

            string uncompressedPath = compress ? path + ".tmp" : path;
            using (FileStream stream = File.Create(uncompressedPath))
            using (AssetsFileWriter writer = new AssetsFileWriter(stream))
            {
                bundle!.file.Write(writer, replacers);
            }

            if (!compress)
                return;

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
                File.Delete(uncompressedPath);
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
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException)
            {
                // a cache é limpa pelo Android se for preciso
            }
        }

        private class NoProgress : IAssetBundleCompressProgress
        {
            public void SetProgress(float progress) { }
        }
    }
}
