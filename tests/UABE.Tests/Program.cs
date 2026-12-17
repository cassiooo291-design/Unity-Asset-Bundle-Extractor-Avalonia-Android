using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET.Texture;
using Newtonsoft.Json.Linq;

namespace UABEAndroid.Tests
{
    // uso: dotnet run -- <classdata.tpk> <pasta com bundles de exemplo>
    internal static class Program
    {
        private static int passed;
        private static readonly List<string> failures = new List<string>();
        private static string classData = "";
        private static string work = "";

        private static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            classData = Path.GetFullPath(args[0]);
            string samples = Path.GetFullPath(args[1]);
            work = Path.Combine(Path.GetTempPath(), "uabe-testes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);

            Test("imagem PNG: gravar e ler", PngRoundTrip);
            Test("nomes das cópias", Names);
            Test("redimensionar imagem", Resizing);
            Test("codificação de texto", Texts);
            foreach (TextureFormat format in Enum.GetValues<TextureFormat>().Distinct().Where(TextureEncoder.CanEncode))
                Test($"converter textura para {format}", () => Encoding_(format));
            Test("modelo 3D: OBJ, GLB e desenho", SimpleMesh);
            Test("tabelas: formatos e edição", TablesSynthetic);
            Test("importar OBJ e GLB", ImportFormats);
            Test("leitor de DLL", ReadAssembly);

            List<string> files = Directory.GetFiles(samples).OrderBy(f => f).ToList();
            Check(files.Count > 0, "não há ficheiros de exemplo");
            Totals totals = new Totals();
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                Check(new FileInfo(file).Length > 1000, $"{name} não foi descarregado (Git LFS)");
                if (UABEAvalonia.FileTypeDetector.DetectFileType(file) == UABEAvalonia.DetectedFileType.Unknown)
                {
                    Console.WriteLine($"\n######## {name}: não é um ficheiro Unity (dados soltos), ignorado");
                    continue;
                }
                Console.WriteLine($"\n######## {name}");
                Test($"{name}: inventário", () => Inventory(file, totals));
                Test($"{name}: guardar sem alterações", () => SaveUnchanged(file));
                Test($"{name}: dumps ida e volta", () => Dumps(file));
                Test($"{name}: texturas", () => Textures(file));
                Test($"{name}: modelos 3D", () => Meshes(file));
                Test($"{name}: duplicar", () => Duplicating(file));
                Test($"{name}: adicionar", () => Adding(file));
                Test($"{name}: tabelas", () => RealTables(file));
                Test($"{name}: importar modelo", () => ImportMesh(file));
                Test($"{name}: duplicar com componentes e referências", () => DeepCopy(file));
                Test($"{name}: texto", () => TextAssets(file));
                Test($"{name}: ficheiros do bundle", () => BundleFiles(file));
                Test($"{name}: ficheiros soltos", () => LooseFiles(file));
            }

            Console.WriteLine($"\nTexturas testadas: {totals.Textures}; modelos 3D: {totals.Meshes}; textos: {totals.Texts}");
            Test("os exemplos cobrem texturas e modelos", () =>
                Check(totals.Textures > 0 && totals.Meshes > 0, "faltam texturas ou modelos nos exemplos"));

            Directory.Delete(work, true);
            Console.WriteLine($"\n{passed} testes passaram, {failures.Count} falharam.");
            foreach (string failure in failures)
                Console.WriteLine("  FALHOU " + failure);
            return failures.Count == 0 ? 0 : 1;
        }

        private class Totals
        {
            public int Textures, Meshes, Texts;
        }

        private static void Test(string name, Action action)
        {
            try
            {
                action();
                passed++;
                Console.WriteLine("ok      " + name);
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex.Message}");
                Console.WriteLine($"FALHOU  {name}\n{ex}");
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        // ---------- sem ficheiros Unity ----------

        private static PixelImage TestImage(int width, int height, bool alpha = true)
        {
            byte[] data = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    // gradientes suaves, com vermelho e azul bem diferentes para apanhar trocas de canais
                    data[i] = (byte)(150 + 100 * x / width);
                    data[i + 1] = (byte)(40 + 160 * y / height);
                    data[i + 2] = (byte)(20 + 60 * (x + y) / (width + height));
                    data[i + 3] = alpha ? (byte)(255 - 200 * y / height) : (byte)255;
                }
            }
            return new PixelImage(width, height, data);
        }

        private static double Error(PixelImage a, PixelImage b, int[] channels)
        {
            Check(a.Width == b.Width && a.Height == b.Height, "tamanhos diferentes");
            double total = 0;
            for (int i = 0; i < a.Width * a.Height; i++)
                foreach (int c in channels)
                    total += Math.Abs(a.Rgba[i * 4 + c] - b.Rgba[i * 4 + c]);
            return total / (a.Width * a.Height * channels.Length);
        }

        private static int[] Channels(TextureFormat format) => format switch
        {
            TextureFormat.Alpha8 => new[] { 3 },
            TextureFormat.R8 or TextureFormat.BC4 => new[] { 0 },
            TextureFormat.BC5 => new[] { 0, 1 },
            _ => AssetSession.HasAlpha(format) ? new[] { 0, 1, 2, 3 } : new[] { 0, 1, 2 }
        };

        private static void Encoding_(TextureFormat format)
        {
            foreach ((int width, int height) in new[] { (64, 64), (24, 40) })
            {
                PixelImage image = TestImage(width, height);
                byte[] data = TextureEncoder.Encode(image, format, 1);
                Check(data.Length == TextureEncoder.EstimateSize(format, width, height),
                      $"tamanho {data.Length}, esperado {TextureEncoder.EstimateSize(format, width, height)}");

                byte[] bgra = AssetSession.DecodePixels(data, format, width, height);
                byte[] rgba = new byte[width * height * 4];
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = bgra[i + 2];
                    rgba[i + 1] = bgra[i + 1];
                    rgba[i + 2] = bgra[i];
                    rgba[i + 3] = bgra[i + 3];
                }
                double error = Error(image, new PixelImage(width, height, rgba), Channels(format));
                Console.WriteLine($"        {format} {width}x{height}: erro médio {error:0.00}");
                double limit = AstcEncoder.BlockSize(format) > 6 ? 14 : 8;
                Check(error < limit, $"erro demasiado alto ({error:0.0}) em {width}x{height}");
            }
        }

        private static void PngRoundTrip()
        {
            PixelImage image = TestImage(31, 17);
            string path = Path.Combine(work, "imagem.png");
            image.SavePng(path);
            PixelImage loaded = PixelImage.Load(path);
            Check(loaded.Width == 31 && loaded.Height == 17, "tamanho errado");
            Check(loaded.Rgba.SequenceEqual(image.Rgba), "pixéis diferentes");
        }

        private static void Resizing()
        {
            PixelImage image = TestImage(64, 32);
            PixelImage same = image.Resize(32, 16).Resize(64, 32);
            Check(Error(image, same, new[] { 0, 1, 2, 3 }) < 5, "redimensionar estragou a imagem");
            Check(image.Resize(100, 7).Width == 100, "largura errada");
        }

        private static void Names()
        {
            Check(AssetSession.NextName("yamal", new[] { "yamal" }) == "yamal1", "yamal -> yamal1");
            Check(AssetSession.NextName("yamal", new[] { "yamal", "yamal1" }) == "yamal2", "yamal -> yamal2");
            Check(AssetSession.NextName("yamal1", new[] { "yamal", "yamal1" }) == "yamal2", "yamal1 -> yamal2");
            Check(AssetSession.NextName("face10", new[] { "face10" }) == "face101", "número que faz parte do nome");
        }

        private static void Texts()
        {
            byte[] plain = Encoding.UTF8.GetBytes("olá");
            byte[] utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("olá")).ToArray();
            byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(plain).ToArray();
            Check(AssetSession.ConvertText(utf16, plain).SequenceEqual(plain), "UTF-16 -> UTF-8");
            Check(AssetSession.ConvertText(bom, plain).SequenceEqual(plain), "retirar BOM");
            Check(AssetSession.ConvertText(plain, bom).SequenceEqual(bom), "manter BOM");
            Check(AssetSession.ConvertText(plain, plain).SequenceEqual(plain), "sem mudanças");
        }

        private static void SimpleMesh()
        {
            MeshModel model = new MeshModel
            {
                Name = "teste",
                Positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
                Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
                Uvs = new float[] { 0, 0, 1, 0, 0, 1 }
            };
            model.SubMeshes.Add(new[] { 0, 1, 2 });
            CheckModel(model);
        }

        private static void CheckModel(MeshModel model)
        {
            string obj = Path.Combine(work, "modelo.obj");
            model.SaveObj(obj);
            string[] lines = File.ReadAllLines(obj);
            Check(lines.Count(l => l.StartsWith("v ")) == model.VertexCount, "OBJ: vértices");
            Check(lines.Count(l => l.StartsWith("f ")) == model.TriangleCount, "OBJ: triângulos");

            string glb = Path.Combine(work, "modelo.glb");
            model.SaveGlb(glb);
            byte[] data = File.ReadAllBytes(glb);
            Check(BitConverter.ToUInt32(data, 0) == 0x46546C67 && BitConverter.ToInt32(data, 8) == data.Length, "GLB: cabeçalho");
            int jsonLength = BitConverter.ToInt32(data, 12);
            JObject json = JObject.Parse(Encoding.UTF8.GetString(data, 20, jsonLength));
            int binaryLength = BitConverter.ToInt32(data, 20 + jsonLength);
            Check(28 + jsonLength + binaryLength == data.Length, "GLB: blocos");
            foreach (JToken view in json["bufferViews"]!)
                Check((int)view["byteOffset"]! + (int)view["byteLength"]! <= binaryLength, "GLB: vista fora dos dados");

            PixelImage picture = MeshRenderer.Render(model, 200, 0.5f, 0.25f, 1);
            int drawn = Enumerable.Range(0, 200 * 200).Count(i => picture.Rgba[i * 4 + 2] != 48);
            Check(drawn > 50, "o desenho ficou vazio");
        }

        // ---------- com ficheiros Unity reais ----------

        private sealed class Opened : IDisposable
        {
            public AssetSession Session = null!;
            public List<AssetItem> Items = new List<AssetItem>();

            public void Dispose() => Session.Dispose();
        }

        private static Opened Open(params string[] paths)
        {
            Opened opened = new Opened
            {
                Session = new AssetSession(Path.Combine(work, Guid.NewGuid().ToString("N")), classData)
            };
            opened.Session.Open(paths);
            if (opened.Session.IsBundle)
            {
                foreach (BundleEntry entry in opened.Session.Entries.Where(e => e.IsSerialized))
                    opened.Session.OpenEntry(entry);
            }
            foreach (OpenAssetsFile file in opened.Session.Files)
                opened.Items.AddRange(opened.Session.ListAssets(file, null));
            return opened;
        }

        private static string SaveCopy(AssetSession session, bool compress)
        {
            string output = Path.Combine(work, Guid.NewGuid().ToString("N") + ".bundle");
            session.SaveBundle(output, compress);
            Check(!File.Exists(output + ".tmp"), "ficou um ficheiro temporário");
            return output;
        }

        private static AssetItem Find(Opened opened, AssetItem like) =>
            opened.Items.Single(i => i.File.Name == like.File.Name && i.Container.PathId == like.Container.PathId);

        private static string Formats(Opened o) => string.Join(", ",
            o.Items.Where(i => i.TypeName == "Texture2D")
             .Select(i => o.Session.GetTextureDetails(i).Format).GroupBy(f => f).Select(g => $"{g.Key} x{g.Count()}"));

        private static void Inventory(string path, Totals totals)
        {
            using Opened o = Open(path);
            Check(o.Items.Count > 0, "sem assets");
            foreach (var group in o.Items.GroupBy(i => i.TypeName))
                Console.WriteLine($"        {group.Key}: {group.Count()}");
            Console.WriteLine($"        Unity {o.Session.GetUnityVersion(o.Session.Files[0])}; texturas: {Formats(o)}");
            totals.Textures += o.Items.Count(i => i.TypeName == "Texture2D");
            totals.Meshes += o.Items.Count(i => i.TypeName == "Mesh");
            totals.Texts += o.Items.Count(i => i.TypeName == "TextAsset");
        }

        private static void SaveUnchanged(string path)
        {
            using Opened o = Open(path);
            foreach (bool compress in new[] { false, true })
            {
                using Opened again = Open(SaveCopy(o.Session, compress));
                Check(again.Items.Count == o.Items.Count, "número de assets diferente");
                foreach (AssetItem item in o.Items)
                {
                    AssetItem other = Find(again, item);
                    Check(other.Name == item.Name && other.TypeName == item.TypeName, "nome ou tipo diferente");
                    Check(o.Session.GetRawData(item).SequenceEqual(again.Session.GetRawData(other)), $"dados diferentes em {item.Name}");
                }
                foreach (BundleEntry entry in o.Session.Entries.Where(e => !e.IsSerialized))
                {
                    string a = Path.Combine(work, "a.bin"), b = Path.Combine(work, "b.bin");
                    o.Session.ExportEntry(entry, a);
                    again.Session.ExportEntry(again.Session.Entries.Single(e => e.Name == entry.Name), b);
                    Check(File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b)), $"recurso {entry.Name} diferente");
                }
            }
        }

        private static void Dumps(string path)
        {
            using Opened o = Open(path);
            List<string> wrong = new List<string>();
            foreach (AssetItem item in o.Items.Where(o.Session.SupportsDump))
            {
                byte[] original = o.Session.GetRawData(item);
                foreach (bool json in new[] { false, true })
                {
                    string dump = Path.Combine(work, "dump");
                    try
                    {
                        o.Session.ExportDump(item, dump, json);
                        o.Session.ImportDump(item, dump, json);
                        if (!o.Session.GetRawData(item).SequenceEqual(original))
                            wrong.Add($"{item.TypeName} {item.Name} ({(json ? "json" : "txt")}): bytes diferentes");
                    }
                    catch (Exception ex)
                    {
                        wrong.Add($"{item.TypeName} {item.Name} ({(json ? "json" : "txt")}): {ex.Message}");
                    }
                    File.WriteAllBytes(dump, original);
                    o.Session.ImportRaw(item, dump);
                }
            }
            Check(wrong.Count == 0, $"{wrong.Count} falhas:\n" + string.Join("\n", wrong.Take(15)));
        }

        private static void Textures(string path)
        {
            using Opened o = Open(path);
            Dictionary<AssetItem, (PixelImage Image, TextureFormat Format)> expected = new();
            bool exact = true;
            foreach (AssetItem item in o.Items.Where(i => i.TypeName == "Texture2D" && Usable(o, i)))
            {
                TextureDetails details = o.Session.GetTextureDetails(item);
                if (details.Width == 0)
                    continue;
                PixelImage image = o.Session.DecodeTexture(item, out string description);
                Console.WriteLine($"        {item.Name}: {description}, {details.MipCount} mips");

                // alterna entre o formato original e RGBA32
                exact = !exact;
                TextureFormat format = exact ? TextureFormat.RGBA32 : AssetSession.SuggestFormat(details.Format);
                o.Session.ReplaceTexture(item, image, format);
                expected[item] = (image, format);
            }
            if (expected.Count == 0)
                return;

            using Opened again = Open(SaveCopy(o.Session, true));
            foreach (var pair in expected)
            {
                AssetItem item = Find(again, pair.Key);
                TextureDetails details = again.Session.GetTextureDetails(item);
                Check(details.Format == pair.Value.Format && details.Width == pair.Value.Image.Width, "definições erradas");
                PixelImage result = again.Session.DecodeTexture(item, out _);
                double error = Error(pair.Value.Image, result, Channels(pair.Value.Format));
                Console.WriteLine($"        {item.Name} -> {pair.Value.Format}: erro {error:0.00}");
                Check(pair.Value.Format == TextureFormat.RGBA32 ? error == 0 : error < 12, $"{item.Name}: erro {error:0.0}");
            }
        }

        private static void Meshes(string path)
        {
            using Opened o = Open(path);
            foreach (AssetItem item in o.Items.Where(i => i.TypeName == "Mesh"))
            {
                MeshModel model = o.Session.ReadMesh(item);
                Console.WriteLine($"        {item.Name}: {model.VertexCount} vértices, {model.TriangleCount} triângulos, " +
                                  $"normais {model.Normals != null}, UV {model.Uvs != null}");
                Check(model.Positions.All(float.IsFinite), "posições inválidas");
                Check(model.Uvs == null || model.Uvs.All(float.IsFinite), "UV inválidas");
                CheckModel(model);
            }
        }

        // o Crunch ainda não é suportado pela app, por isso estas texturas ficam de fora dos testes
        private static bool Usable(Opened o, AssetItem item) =>
            item.TypeName != "Texture2D" || !o.Session.GetTextureDetails(item).Format.ToString().Contains("Crunched");

        private static AssetItem? Sample(Opened o) =>
            o.Items.FirstOrDefault(i => i.TypeName == "Texture2D" && Usable(o, i)) ??
            o.Items.FirstOrDefault(i => i.TypeName is "TextAsset" or "Mesh" or "Material" or "Sprite");

        private static void Duplicating(string path)
        {
            using Opened o = Open(path);
            AssetItem? source = Sample(o);
            if (source == null)
                return;

            string name = AssetSession.NextName(source.Name, o.Items.Select(i => i.Name));
            AssetItem first = o.Session.Duplicate(source, name, out bool registered);
            AssetItem second = o.Session.Duplicate(source, name + "_b", out bool registeredToo);
            Check(first.Name == name, $"nome {first.Name}");
            Check(first.Container.PathId != second.Container.PathId, "IDs repetidos");
            bool hasList = o.Items.Any(i => i.TypeName == "AssetBundle");
            Console.WriteLine($"        {source.Name} -> {name}; registado: {registered}");
            Check(!hasList || registered == registeredToo, "registo inconsistente");

            foreach (bool compress in new[] { false, true })
            {
                using Opened again = Open(SaveCopy(o.Session, compress));
                Check(again.Items.Count == o.Items.Count + 2, "a cópia não ficou gravada");
                AssetItem copy = Find(again, first);
                Check(copy.Name == name && copy.TypeName == source.TypeName, $"cópia errada: {copy.Name}");
                if (source.TypeName == "Texture2D")
                {
                    PixelImage a = o.Session.DecodeTexture(source, out _);
                    PixelImage b = again.Session.DecodeTexture(copy, out _);
                    Check(a.Rgba.SequenceEqual(b.Rgba), "imagem da cópia diferente");
                }
                if (registered)
                {
                    AssetItem list = again.Items.Single(i => i.TypeName == "AssetBundle" && i.File.Name == copy.File.Name);
                    string dump = Path.Combine(work, "lista.txt");
                    again.Session.ExportDump(list, dump, false);
                    string text = File.ReadAllText(dump);
                    Check(text.Contains($"m_PathID = {copy.Container.PathId}"), "a lista do bundle não aponta para a cópia");
                    Check(text.Contains(name.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase), "o nome não está na lista");
                }
                List<AssetItem> found = again.Session.SearchContent(name.ToUpperInvariant(), out int skipped);
                Check(skipped == 0 && found.Any(i => i.Container.PathId == copy.Container.PathId), "a pesquisa não encontrou a cópia");

                // duplicar outra vez num ficheiro já guardado
                again.Session.Duplicate(copy, name + "_c", out _);
                using Opened third = Open(SaveCopy(again.Session, compress));
                Check(third.Items.Count == o.Items.Count + 3, "segunda geração não ficou gravada");
            }
        }

        private static void Adding(string path)
        {
            using Opened o = Open(path);
            AssetItem? template = o.Items.FirstOrDefault(i => i.TypeName == "Texture2D" && Usable(o, i));
            if (template == null)
                return;

            // uma conversão que falha não pode deixar restos
            try
            {
                o.Session.Add(template, "falha", i => o.Session.ReplaceTexture(i, TestImage(8, 8), TextureFormat.PVRTC_RGB4), out _);
                throw new Exception("devia ter falhado");
            }
            catch (NotSupportedException)
            {
            }
            Check(!o.Session.HasUnsavedChanges && template.File.Added.Count == 0 && template.File.Changes.Count == 0,
                  "ficaram restos de uma adição falhada");

            PixelImage image = TestImage(128, 64);
            TextureFormat format = AssetSession.SuggestFormat(o.Session.GetTextureDetails(template).Format);
            AssetItem added = o.Session.Add(template, "yamal_novo",
                i => o.Session.ReplaceTexture(i, image, format), out bool registered);
            using Opened again = Open(SaveCopy(o.Session, true));
            AssetItem result = Find(again, added);
            Check(result.Name == "yamal_novo", "nome errado");
            double error = Error(image, again.Session.DecodeTexture(result, out _), Channels(format));
            Console.WriteLine($"        adicionada em {format}, erro {error:0.00}, registada {registered}");
            Check(error < 12, $"imagem errada ({error:0.0})");
            // o modelo não muda
            Check(o.Session.GetRawData(template).SequenceEqual(again.Session.GetRawData(Find(again, template))), "o modelo mudou");
        }

        private static void TextAssets(string path)
        {
            using Opened o = Open(path);
            AssetItem? text = o.Items.FirstOrDefault(i => i.TypeName == "TextAsset");
            if (text == null)
                return;

            string input = Path.Combine(work, "texto.txt");
            File.WriteAllText(input, "yamal = 10\nolá", new UTF8Encoding(false));
            o.Session.ImportText(text, input);
            using Opened again = Open(SaveCopy(o.Session, false));
            string result = Encoding.UTF8.GetString(again.Session.GetText(Find(again, text))).TrimStart('﻿');
            Check(result == "yamal = 10\nolá", "texto diferente");
            Check(again.Session.SearchContent("YAMAL = 10", out _).Count == 1, "pesquisa de texto");
        }

        private static void BundleFiles(string path)
        {
            using Opened o = Open(path);
            byte[] data = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
            o.Session.AddEntry("novo.resS", data);
            string output = SaveCopy(o.Session, true);
            using Opened again = Open(output);
            Check(again.Session.Entries.Count == o.Session.Entries.Count, "o ficheiro novo não ficou no bundle");
            string copy = Path.Combine(work, "novo.bin");
            again.Session.ExportEntry(again.Session.Entries.Single(e => e.Name == "novo.resS"), copy);
            Check(File.ReadAllBytes(copy).SequenceEqual(data), "conteúdo diferente");
            Check(again.Items.Count == o.Items.Count, "assets perdidos");

            // sem espaço livre, abrir tem de falhar com uma mensagem clara
            AssetSession.FreeSpace = _ => 0;
            try
            {
                using Opened none = Open(path);
                none.Session.SaveBundle(Path.Combine(work, "sem-espaco"), true);
                throw new Exception("devia ter falhado por falta de espaço");
            }
            catch (IOException ex) when (ex.Message.Contains("espaço"))
            {
            }
            finally
            {
                AssetSession.FreeSpace = null;
            }
        }

        private static void LooseFiles(string path)
        {
            string folder = Path.Combine(work, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            List<string> paths = new List<string>();
            using (Opened o = Open(path))
            {
                foreach (BundleEntry entry in o.Session.Entries)
                {
                    string target = Path.Combine(folder, entry.Name);
                    o.Session.ExportEntry(entry, target);
                    paths.Add(target);
                }
            }

            using Opened loose = Open(paths.ToArray());
            AssetItem? source = Sample(loose);
            if (source == null)
                return;
            if (source.TypeName == "Texture2D")
                loose.Session.DecodeTexture(source, out _);

            AssetItem copy = loose.Session.Duplicate(source, source.Name + "_solto", out _);
            string output = Path.Combine(folder, "guardado.assets");
            loose.Session.SaveAssetsFile(source.File, output);
            using Opened again = Open(output);
            Check(again.Items.Count == loose.Items.Count(i => i.File == source.File) + 1, "número de assets errado");
            Check(again.Items.Any(i => i.Container.PathId == copy.Container.PathId && i.Name == copy.Name), "cópia em falta");
        }

        // ---------- ferramentas da versão 0.5 ----------

        private static byte[] Short(string text) => new[] { (byte)Encoding.UTF8.GetByteCount(text) }.Concat(Encoding.UTF8.GetBytes(text)).ToArray();

        private static void TablesSynthetic()
        {
            // StarPlayerAppearance
            List<byte> star = new List<byte>(BitConverter.GetBytes(3));
            foreach (var (id, names) in new[] { (111325, new[] { "Head_Enzo_lod1", "hair_Enzo", "hair_Enzo", "face_Enzo", "Enzo Fernández" }),
                                                (118785, new[] { "", "", "", "", "Bettinelli" }),
                                                (100342, new[] { "head_Foden_lod1", "hair_Foden", "hair_Foden", "face_Foden", "Foden" }) })
            {
                star.AddRange(BitConverter.GetBytes(id));
                foreach (string n in names)
                    star.AddRange(Short(n));
            }
            TableModel? t = TableModel.TryLoad(star.ToArray());
            Check(t != null && t.Kind == TableKind.Appearance && t.Rows.Count == 3, "StarPlayerAppearance não reconhecida");
            Check(t!.Rows[0][5] == "Enzo Fernández", "UTF-8 errado");
            Check(t.Save().SequenceEqual(star), "StarPlayerAppearance mudou ao guardar sem editar");
            t.Rows.Add(t.CopyRow(0));
            t.Rows[3][0] = "999";
            t.Rows[3][1] = "Head_Novo_lod1";
            TableModel? again = TableModel.TryLoad(t.Save());
            Check(again != null && again.Rows.Count == 4 && again.Rows[3][0] == "999" && again.Rows[3][1] == "Head_Novo_lod1", "linha nova perdida");
            t.Rows[3][0] = "abc";
            Check(t.Validate() != null, "ID inválido aceite");

            // GlobalTables (com resto no fim)
            List<byte> lists = new List<byte>();
            foreach (string[] names in new[] { new[] { "None", "Beard0", "Beard1", "Beard2" }, new[] { "None", "face_a", "face_b", "face_c", "face_d" } })
            {
                lists.AddRange(BitConverter.GetBytes(names.Length));
                foreach (string n in names)
                    lists.AddRange(Short(n));
            }
            lists.AddRange(Short("sobra"));
            TableModel? g = TableModel.TryLoad(lists.ToArray());
            Check(g != null && g.Kind == TableKind.NameLists && g.Rows.Count == 9, "GlobalTables não reconhecida");
            Check(g!.Save().SequenceEqual(lists), "GlobalTables mudou ao guardar sem editar");
            g.Rows.Add(new[] { "2", "face_nova" });
            TableModel? g2 = TableModel.TryLoad(g.Save());
            Check(g2 != null && g2.Rows.Count == 10 && g2.Rows.Any(r => r[0] == "2" && r[1] == "face_nova"), "nome novo perdido");

            // CSV com aspas, BOM e CRLF
            byte[] csv = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("id,nome,nota\r\n1,\"Silva, João\",\"diz \"\"olá\"\"\"\r\n2,Ana,x\r\n")).ToArray();
            TableModel? c = TableModel.TryLoad(csv);
            Check(c != null && c.Kind == TableKind.Delimited && c.Rows.Count == 2 && c.Columns.Count == 3, "CSV não reconhecido");
            Check(c!.Rows[0][1] == "Silva, João" && c.Rows[0][2] == "diz \"olá\"", "aspas mal lidas");
            Check(c.Save().SequenceEqual(csv), "CSV mudou ao guardar sem editar");
            c.Rows.Add(c.NewRow());
            Check(TableModel.TryLoad(c.Save())!.Rows.Count == 3, "linha nova do CSV perdida");

            // texto simples e binário
            TableModel? lines = TableModel.TryLoad(Encoding.UTF8.GetBytes("um\ndois\ntres"));
            Check(lines != null && lines.Kind == TableKind.Lines && lines.Rows.Count == 3, "texto simples");
            Check(TableModel.TryLoad(new byte[] { 1, 2, 3, 0, 255, 254, 0, 0, 9 }) == null, "binário aceite como tabela");
        }

        private static void ImportFormats()
        {
            string obj = "o teste\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\n" +
                         "usemtl a\nf 1/1 2/2 3/3\nusemtl b\nf 1/1 3/3 4/4\n";
            MeshModel m = MeshLoader.LoadObj(obj, "teste");
            Check(m.VertexCount == 4 && m.SubMeshes.Count == 2 && m.TriangleCount == 2 && m.Uvs != null, "OBJ lido mal");
            string neg = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1\n";
            Check(MeshLoader.LoadObj(neg, "n").TriangleCount == 1, "índices negativos");
            string quad = "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3 4\n";
            Check(MeshLoader.LoadObj(quad, "q").TriangleCount == 2, "quad não triangulado");

            // GLB: gravar e voltar a ler
            m.Normals = MeshLoader.ComputeNormals(m);
            string glb = Path.Combine(work, "ida.glb");
            m.SaveGlb(glb);
            MeshModel back = MeshLoader.Load(glb);
            Check(back.VertexCount == m.VertexCount && back.SubMeshes.Count == 2 && back.TriangleCount == 2, "GLB ida e volta");
            Check(back.Uvs != null && back.Uvs.Zip(m.Uvs!, (a, b) => MathF.Abs(a - b)).All(d => d < 1e-5f), "UV do GLB mudaram");
            string objPath = Path.Combine(work, "ida.obj");
            m.SaveObj(objPath);
            Check(MeshLoader.Load(objPath).TriangleCount == 2, "OBJ ida e volta");
            // cópia temporária sem extensão: o tipo vem do nome original
            string semExtensao = Path.Combine(work, "temporario");
            File.Copy(glb, semExtensao, true);
            Check(MeshLoader.Load(semExtensao, "trave.glb").TriangleCount == 2, "GLB sem extensão no caminho");
            File.Copy(objPath, semExtensao, true);
            Check(MeshLoader.Load(semExtensao, "trave.OBJ").TriangleCount == 2, "OBJ sem extensão no caminho");

            // ajustar ao original: mesma maior dimensão e mesmo centro, sem deformar
            MeshModel grande = MeshLoader.Load(objPath);
            for (int i = 0; i < grande.Positions.Length; i++)
                grande.Positions[i] = grande.Positions[i] * 10 + 5;
            float[] antes = m.GetBounds();
            float fator = grande.FitTo(m);
            float[] depois = grande.GetBounds();
            Check(MathF.Abs(fator - 0.1f) < 1e-4f, "fator do ajuste");
            Check(Enumerable.Range(0, 6).All(k => MathF.Abs(antes[k] - depois[k]) < 1e-3f), "ajuste: caixa igual à do original");
        }

        private static void ReadAssembly()
        {
            string dll = typeof(AssetSession).Assembly.Location;
            GameAssembly assembly = GameAssembly.Load(dll);
            GameClass? c = assembly.Classes.FirstOrDefault(x => x.Name == "TableModel");
            Check(c != null, "classe TableModel não encontrada");
            Check(c!.Fields.Any(f => f.Name == "delimiter" && f.Type == "char"), "campo delimiter");
            Check(c.Methods.Contains("TryLoad"), "método TryLoad");
            Check(assembly.Search("tablemodel").Count > 0, "pesquisa");
        }

        private static void RealTables(string path)
        {
            using Opened o = Open(path);
            int recognised = 0;
            foreach (AssetItem item in o.Items.Where(i => i.TypeName == "TextAsset").Take(80))
            {
                TableModel? table = o.Session.LoadTable(item);
                if (table == null)
                    continue;
                recognised++;
                byte[] original = o.Session.GetText(item);
                if (table.Kind != TableKind.Delimited && table.Kind != TableKind.Lines)
                    Check(table.Save().SequenceEqual(original), $"{item.Name}: a tabela mudou ao guardar sem editar");
                o.Session.SaveTable(item, table);
                TableModel? again = o.Session.LoadTable(item);
                Check(again != null && again.Rows.Count == table.Rows.Count, $"{item.Name}: linhas diferentes depois de guardar");
            }
            Console.WriteLine($"        tabelas reconhecidas: {recognised}");
            Check(o.Session.ListTextAssets().Count >= o.Items.Count(i => i.TypeName == "TextAsset"), "lista de TextAsset incompleta");
        }

        private static MeshModel Quad()
        {
            MeshModel model = new MeshModel
            {
                Positions = new float[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0.5f },
                Uvs = new float[] { 0, 0, 1, 0, 1, 1, 0, 1 }
            };
            model.SubMeshes.Add(new[] { 0, 1, 2 });
            model.SubMeshes.Add(new[] { 0, 2, 3 });
            return model;
        }

        private static void ImportMesh(string path)
        {
            using Opened o = Open(path);
            foreach (AssetItem item in o.Items.Where(i => i.TypeName == "Mesh").Take(40))
            {
                MeshModel before;
                try
                {
                    before = o.Session.ReadMesh(item);
                    o.Session.ReplaceMesh(item, Quad());
                }
                catch (NotSupportedException ex)
                {
                    Console.WriteLine($"        {item.Name}: {ex.Message}");
                    continue;
                }

                MeshModel after = o.Session.ReadMesh(item);
                Check(after.VertexCount == 4 && after.TriangleCount == 2 && after.SubMeshes.Count == 2, "o modelo importado mudou");
                Check(Math.Abs(after.Positions[10] - 1) < 1e-5f && Math.Abs(after.Positions[11] - 0.5f) < 1e-5f, "posições mudaram");
                Check(after.Uvs != null && Math.Abs(after.Uvs[2] - 1) < 1e-5f, "UV mudaram");
                Console.WriteLine($"        {item.Name}: {before.VertexCount} -> 4 vértices");

                using Opened again = Open(SaveCopy(o.Session, true));
                MeshModel saved = again.Session.ReadMesh(Find(again, item));
                Check(saved.VertexCount == 4 && saved.TriangleCount == 2, "o modelo importado não ficou gravado");
                return;
            }
        }

        private static void DeepCopy(string path)
        {
            using Opened o = Open(path);
            foreach (AssetItem go in o.Items.Where(i => i.TypeName == "GameObject").Take(200))
            {
                byte[] raw = o.Session.GetRawData(go);
                int count = BitConverter.ToInt32(raw, 0);
                if (count < 2 || count > 20)
                    continue;

                HashSet<long> ids = o.Items.Select(i => i.Container.PathId).ToHashSet();
                long[] components = Enumerable.Range(0, count).Select(i => BitConverter.ToInt64(raw, 4 + i * 12 + 4)).ToArray();
                if (components.Any(c => !ids.Contains(c)))
                    continue;

                // onde é usado: o GameObject aponta para o primeiro componente
                AssetItem first = o.Items.Single(i => i.Container.PathId == components[0]);
                Check(o.Session.FindReferences(first, out _).Any(i => i.Container.PathId == go.Container.PathId),
                      "o GameObject não aparece em 'onde é usado' do seu componente");

                DeepCopyResult result = o.Session.DuplicateWithComponents(go, go.Name + "_copia", true);
                Check(result.Components == count, "número de componentes copiados");
                byte[] copy = o.Session.GetRawData(result.Root);
                Check(BitConverter.ToInt32(copy, 0) == count, "componentes do GameObject novo");
                Console.WriteLine($"        {go.Name} -> {result.Root.Name}: {result.Components} componentes, malha copiada {result.MeshCopied}, registado {result.Registered}");

                using Opened again = Open(SaveCopy(o.Session, true));
                AssetItem savedRoot = Find(again, result.Root);
                Check(savedRoot.Name == go.Name + "_copia", "nome da cópia");
                byte[] saved = again.Session.GetRawData(savedRoot);
                for (int i = 0; i < count; i++)
                {
                    long id = BitConverter.ToInt64(saved, 4 + i * 12 + 4);
                    Check(id != components[i], "o componente não foi copiado");
                    AssetItem part = again.Items.Single(x => x.Container.PathId == id);
                    byte[] data = again.Session.GetRawData(part);
                    Check(BitConverter.ToInt64(data, 4) == savedRoot.Container.PathId, "o componente aponta para o GameObject errado");
                }
                return;
            }
        }
    }
}
