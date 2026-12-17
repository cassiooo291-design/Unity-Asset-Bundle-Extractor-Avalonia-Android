using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetsTools.NET.Texture;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace UABEAndroid
{
    // Substituir com conversão, duplicar, adicionar, pesquisar e modelos 3D.
    public partial class MainView
    {
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tga" };
        private static readonly string[] FontExtensions = { ".ttf", ".otf" };
        private static readonly string[] TextExtensions = { ".txt", ".json", ".xml", ".csv", ".bytes", ".lua", ".ini", ".yaml" };

        private static bool HasExtension(string name, string[] extensions) =>
            extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

        // botão que apenas abre outro ecrã
        private Button PageButton(string text, string title, Func<Control> build)
        {
            Button button = Ui.Button(text);
            button.Click += (_, _) =>
            {
                if (busy)
                    return;
                Status("");
                Navigate(title, build);
            };
            return button;
        }

        // Escolhe um ficheiro, copia-o para a cache e apaga a cópia no fim.
        private async Task PickFile(string title, Func<string, string, Task> use)
        {
            IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            IReadOnlyList<IStorageFile> picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title });
            if (picked.Count == 0)
                return;

            // sem ficheiro aberto (por exemplo ao carregar uma DLL no ecrã inicial) não há sessão
            session?.EnsureSpace((long)((await picked[0].GetBasicPropertiesAsync()).Size ?? 0));
            string temp = TempPath();
            try
            {
                await CopyFromStorage(picked[0], temp);
                await use(temp, picked[0].Name);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        // ---------- substituir ----------

        // O ficheiro escolhido é convertido conforme o tipo do item que vai ser substituído.
        private Task Replace(AssetItem item, bool raw = false)
        {
            AssetSession current = session!;
            return PickFile("Escolher o ficheiro novo", async (path, name) =>
            {
                if (HasExtension(name, ImageExtensions))
                {
                    if (item.TypeName != "Texture2D")
                        throw new NotSupportedException($"Uma imagem só pode substituir uma Texture2D, não um {item.TypeName}.");

                    (PixelImage image, TextureDetails details) = await Task.Run(
                        () => (PixelImage.Load(path), current.GetTextureDetails(item)));
                    Navigate("Converter imagem", () => BuildReplaceTexture(item, image, details));
                    return;
                }

                if (HasExtension(name, FontExtensions))
                {
                    if (item.TypeName != "Font")
                        throw new NotSupportedException($"Uma fonte só pode substituir um Font, não um {item.TypeName}.");
                    await Task.Run(() => current.ReplaceFont(item, path));
                }
                else if (item.TypeName == "TextAsset" && (!raw || HasExtension(name, TextExtensions)))
                {
                    await Task.Run(() => current.ImportText(item, path));
                }
                else if (raw && name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Run(() => current.ImportRaw(item, path));
                }
                else if (raw)
                {
                    throw new NotSupportedException(
                        "Aqui só entram dados em bruto (.dat). Para converter, usa uma imagem numa Texture2D, " +
                        "uma fonte num Font ou texto num TextAsset.");
                }
                else
                {
                    throw new NotSupportedException(item.TypeName == "Texture2D"
                        ? "Escolhe uma imagem PNG, JPG, BMP ou TGA."
                        : "Escolhe um ficheiro TTF ou OTF.");
                }

                Refresh();
                Status("Substituído. Falta guardar o ficheiro.");
            });
        }

        private Control BuildReplaceTexture(AssetItem item, PixelImage image, TextureDetails original)
        {
            AssetSession current = session!;
            return BuildConvert(image, original, original.Format, true, null, async (converted, format, _) =>
            {
                await Task.Run(() => current.ReplaceTexture(item, converted, format));
                history.Pop();
                Refresh();
                Status($"Convertido e substituído: {converted.Width} × {converted.Height} · {format}. Falta guardar o ficheiro.");
            });
        }

        // Ecrã de conversão: mostra o formato original e o novo, e avisa sobre qualidade e tamanho.
        private Control BuildConvert(PixelImage image, TextureDetails original, TextureFormat usual, bool replacing,
                                     string? suggestedName, Func<PixelImage, TextureFormat, string, Task> apply)
        {
            TextureFormat suggested = AssetSession.SuggestFormat(usual);
            List<TextureFormat> formats = new List<TextureFormat> { suggested };
            if (suggested != TextureFormat.RGBA32)
                formats.Add(TextureFormat.RGBA32);

            bool differentSize = image.Width != original.Width || image.Height != original.Height;
            bool transparent = image.HasTransparency();
            TextureFormat chosen = suggested;

            StackPanel summary = Ui.Column(6);
            summary.Children.Add(Ui.Text(
                $"{(replacing ? "Original" : "Usado aqui")}: {original.Width} × {original.Height} · {original.Format}", 14));
            summary.Children.Add(Ui.Text($"A tua imagem: {image.Width} × {image.Height}", 14));

            TextBox? nameBox = suggestedName == null ? null : new TextBox { Text = suggestedName, MinHeight = 48 };

            CheckBox resize = new CheckBox
            {
                Content = Ui.Text($"Redimensionar para {original.Width} × {original.Height} (recomendado)", 14),
                IsChecked = true, IsVisible = replacing && differentSize, MinHeight = 44
            };
            TextBlock notes = Ui.Text("", 13, false, Ui.Muted);

            void Update()
            {
                bool resizing = resize.IsVisible && resize.IsChecked == true;
                int width = resizing ? original.Width : image.Width;
                int height = resizing ? original.Height : image.Height;
                bool mips = original.MipCount > 1 && (width & (width - 1)) == 0 && (height & (height - 1)) == 0;
                long size = TextureEncoder.EstimateSize(chosen, width, height);
                if (mips)
                    size = size * 4 / 3;

                List<string> lines = new List<string>
                {
                    $"Resultado: {width} × {height} · {chosen} · cerca de {Ui.FormatSize(size)}"
                };
                if (suggested != usual)
                    lines.Add($"⚠ A app não consegue criar {usual}; no lugar dele propõe {suggested}.");
                if (chosen == TextureFormat.RGBA32)
                    lines.Add("Sem perda de qualidade, mas ocupa mais espaço e memória no jogo.");
                else if (AstcEncoder.BlockSize(chosen) > 0)
                    lines.Add("⚠ A conversão para ASTC é básica. Se a qualidade não agradar, usa RGBA32.");
                else if (TextureEncoder.UsesBlocksOf4(chosen) || chosen is TextureFormat.RGB565 or TextureFormat.RGBA4444
                                                                       or TextureFormat.ARGB4444)
                    lines.Add("Formato comprimido: perde um pouco de qualidade.");
                if (transparent && !AssetSession.HasAlpha(chosen))
                    lines.Add("⚠ A tua imagem tem transparência e este formato não a guarda.");
                if (TextureEncoder.UsesBlocksOf4(chosen) && (width % 4 != 0 || height % 4 != 0))
                    lines.Add("⚠ Neste formato o tamanho deve ser múltiplo de 4.");
                if (replacing && !resizing && differentSize)
                    lines.Add("⚠ O tamanho muda. Rostos, atlas e sprites podem precisar do tamanho original.");
                if (original.MipCount > 1 && !mips)
                    lines.Add("⚠ Sem mipmaps, porque o tamanho não é uma potência de 2.");
                notes.Text = string.Join("\n", lines);
            }

            StackPanel options = Ui.Column(4);
            options.Children.Add(Ui.Text("CONVERTER PARA", 11, true, Ui.Muted));
            foreach (TextureFormat format in formats)
            {
                string label = format == TextureFormat.RGBA32 && format != suggested
                    ? "RGBA32 (sem perda)"
                    : $"{format} ({(replacing && format == original.Format ? "o formato atual" : "recomendado")})";
                RadioButton option = new RadioButton
                {
                    Content = Ui.Text(label, 14), IsChecked = format == chosen, GroupName = "textura", MinHeight = 44
                };
                option.IsCheckedChanged += (_, _) =>
                {
                    if (option.IsChecked == true)
                    {
                        chosen = format;
                        Update();
                    }
                };
                options.Children.Add(option);
            }
            resize.IsCheckedChanged += (_, _) => Update();
            Update();

            List<Control> controls = new List<Control> { Ui.Card(summary) };
            if (nameBox != null)
            {
                controls.Add(Ui.Text("NOME", 11, true, Ui.Muted));
                controls.Add(nameBox);
            }
            controls.Add(Ui.Card(options));
            controls.Add(resize);
            controls.Add(Ui.Card(notes));
            controls.Add(ActionButton(replacing ? "Converter e substituir" : "Converter e adicionar", async () =>
            {
                PixelImage source = image;
                if (resize.IsVisible && resize.IsChecked == true)
                    source = await Task.Run(() => image.Resize(original.Width, original.Height));
                Status("A converter…");
                await apply(source, chosen, nameBox?.Text?.Trim() ?? "");
            }, true));
            return Ui.Page(controls.ToArray());
        }

        // ---------- duplicar ----------

        private List<AssetItem> ListOf(OpenAssetsFile file)
        {
            if (!openLists.TryGetValue(file, out List<AssetItem>? list))
                openLists[file] = list = session!.ListAssets(file, null);
            return list;
        }

        private Control BuildDuplicate(AssetItem item)
        {
            AssetSession current = session!;
            List<AssetItem> list = ListOf(item.File);
            bool named = item.Name != "Sem nome";
            TextBox input = new TextBox
            {
                Text = named ? AssetSession.NextName(item.Name, list.Select(i => i.Name)) : "",
                IsEnabled = named, MinHeight = 48
            };

            StackPanel info = Ui.Column(6);
            info.Children.Add(Ui.Text($"Cópia de {item.Name} ({item.TypeName})", 15, true));
            info.Children.Add(Ui.Text(
                "A cópia recebe um ID novo e, quando possível, é registada na lista do bundle. " +
                "O jogo só a usa se algo apontar para ela (por exemplo o banco de dados do jogo).", 13, false, Ui.Muted));
            CheckBox components = new CheckBox
            {
                Content = Ui.Text("Copiar também os componentes (Transform, renderizador, scripts)", 14),
                IsChecked = true, IsVisible = item.TypeName == "GameObject", MinHeight = 44
            };
            CheckBox mesh = new CheckBox
            {
                Content = Ui.Text("Copiar também a malha (para trocar o modelo sem mexer no original)", 14),
                IsChecked = true, IsVisible = item.TypeName == "GameObject", MinHeight = 44
            };
            if (item.TypeName == "GameObject")
                info.Children.Add(Ui.Text("Materiais e texturas continuam partilhados com o original.", 13, false, Ui.Muted));

            return Ui.Page(Ui.Card(info), Ui.Text("NOME DA CÓPIA", 11, true, Ui.Muted), input, components, mesh,
                ActionButton("Duplicar", async () =>
                {
                    string name = input.Text?.Trim() ?? "";
                    if (named && name.Length == 0)
                        throw new InvalidOperationException("Escreve um nome.");
                    if (named && list.Any(i => i.TypeName == item.TypeName &&
                                               string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Já existe um {item.TypeName} chamado {name}.");

                    if (item.TypeName == "GameObject" && components.IsChecked == true)
                    {
                        bool copyMesh = mesh.IsChecked == true;
                        DeepCopyResult result = await Task.Run(() => current.DuplicateWithComponents(item, name, copyMesh));
                        ShowNewItem(list, result.Root, result.Registered,
                            $"{result.Components} componentes copiados" + (result.MeshCopied ? " e a malha. " : ". ") +
                            (result.Warning != null ? result.Warning + " " : ""));
                        return;
                    }

                    bool registered = false;
                    AssetItem copy = await Task.Run(() => current.Duplicate(item, name, out registered));
                    ShowNewItem(list, copy, registered);
                }, true));
        }

        // Acrescenta o item à lista, fecha o ecrã atual e mostra o item novo.
        private void ShowNewItem(List<AssetItem> list, AssetItem item, bool registered, string extra = "")
        {
            list.Add(item);
            foreach (AssetItem existing in list)
                session!.Sync(existing);
            history.Pop();
            Navigate(item.Name, () => BuildAsset(item));
            Status($"Criado: {item.Name} (ID {item.Container.PathId}). " + extra +
                   (registered ? "Registado na lista do bundle. " : "Não há lista do bundle onde o registar. ") +
                   "Falta guardar o ficheiro.");
        }

        // ---------- adicionar ----------

        private Task AddAsset(OpenAssetsFile file)
        {
            AssetSession current = session!;
            return PickFile("Escolher imagem, texto ou fonte", async (path, fileName) =>
            {
                string type = HasExtension(fileName, ImageExtensions) ? "Texture2D"
                    : HasExtension(fileName, FontExtensions) ? "Font"
                    : HasExtension(fileName, TextExtensions) ? "TextAsset"
                    : throw new NotSupportedException("Para adicionar, escolhe uma imagem, um ficheiro de texto ou uma fonte TTF/OTF.");

                List<AssetItem> list = ListOf(file);
                List<AssetItem> templates = list.Where(i => i.TypeName == type).ToList();
                if (templates.Count == 0)
                {
                    throw new NotSupportedException(
                        $"Este ficheiro não tem nenhum {type} para servir de modelo. Adiciona-o num ficheiro que já tenha um.");
                }

                string stem = Path.GetFileNameWithoutExtension(fileName);
                if (templates.Any(i => string.Equals(i.Name, stem, StringComparison.OrdinalIgnoreCase)))
                    stem = AssetSession.NextName(stem, templates.Select(i => i.Name));

                // a cópia fica na cache até o utilizador confirmar no ecrã seguinte
                byte[] data = await File.ReadAllBytesAsync(path);

                if (type == "Texture2D")
                {
                    PixelImage image = await Task.Run(() => PixelImage.Load(path));
                    (AssetItem template, TextureDetails details) = await Task.Run(() => UsualTexture(current, templates));
                    Navigate("Adicionar textura", () => BuildConvert(image, details, details.Format, false, stem,
                        (converted, format, name) => AddItem(list, templates, template, name,
                            item => current.ReplaceTexture(item, converted, format))));
                }
                else
                {
                    Navigate("Adicionar", () => BuildAddFile(type, stem, name => AddItem(list, templates, templates[0], name, item =>
                    {
                        string copy = TempPath();
                        try
                        {
                            File.WriteAllBytes(copy, data);
                            if (type == "Font")
                                current.ReplaceFont(item, copy);
                            else
                                current.ImportText(item, copy);
                        }
                        finally
                        {
                            File.Delete(copy);
                        }
                    })));
                }
            });
        }

        // o formato de textura mais usado no ficheiro, e uma textura com esse formato para modelo
        private static (AssetItem, TextureDetails) UsualTexture(AssetSession current, List<AssetItem> templates)
        {
            List<(AssetItem Item, TextureDetails Details)> found = new List<(AssetItem, TextureDetails)>();
            foreach (AssetItem item in templates.Take(300))
            {
                try
                {
                    found.Add((item, current.GetTextureDetails(item)));
                }
                catch
                {
                    // um modelo ilegível não serve
                }
            }
            if (found.Count == 0)
                throw new NotSupportedException("Não foi possível ler as texturas deste ficheiro.");

            return found.GroupBy(f => f.Details.Format).OrderByDescending(g => g.Count()).First().First();
        }

        private Control BuildAddFile(string type, string suggestedName, Func<string, Task> add)
        {
            TextBox input = new TextBox { Text = suggestedName, MinHeight = 48 };
            return Ui.Page(
                Ui.Card(Ui.Text($"Vai ser criado um {type} novo, com as definições de um que já existe neste ficheiro.", 14)),
                Ui.Text("NOME", 11, true, Ui.Muted), input,
                ActionButton("Adicionar", () => add(input.Text?.Trim() ?? ""), true));
        }

        private async Task AddItem(List<AssetItem> list, List<AssetItem> sameType, AssetItem template, string name,
                                   Action<AssetItem> fill)
        {
            if (name.Length == 0)
                throw new InvalidOperationException("Escreve um nome.");
            if (sameType.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Já existe um {template.TypeName} chamado {name}.");

            AssetSession current = session!;
            bool registered = false;
            AssetItem item = await Task.Run(() => current.Add(template, name, fill, out registered));
            ShowNewItem(list, item, registered);
        }

        private Task AddBundleFile()
        {
            AssetSession current = session!;
            return PickFile("Escolher ficheiro a adicionar ao bundle", async (path, name) =>
            {
                current.EnsureSpace(new FileInfo(path).Length);
                await Task.Run(() => current.AddEntry(SafeName(name), File.ReadAllBytes(path)));
                containerPage = null;
                Refresh();
                Status($"{name} adicionado ao bundle. Falta guardar.");
            });
        }

        // ---------- pesquisar ----------

        private Control BuildSearch()
        {
            AssetSession current = session!;
            TextBox input = new TextBox { Watermark = "Texto a procurar, por exemplo um nome", MinHeight = 48 };

            return Ui.Page(
                Ui.Card(Ui.Text("Procura nos nomes e no conteúdo de todos os assets do ficheiro aberto, " +
                                "sem distinguir maiúsculas. Útil para descobrir onde está o banco de dados.", 14)),
                input,
                ActionButton("Procurar", async () =>
                {
                    string text = input.Text?.Trim() ?? "";
                    if (text.Length < 2)
                        throw new InvalidOperationException("Escreve pelo menos 2 letras.");

                    Status("A procurar…");
                    int skipped = 0;
                    List<AssetItem> found = await Task.Run(() => current.SearchContent(text, out skipped));
                    string note = skipped > 0
                        ? $" {skipped} ficheiros sem versão do Unity ficaram de fora (abre-os primeiro)."
                        : "";
                    if (found.Count == 0)
                    {
                        Status($"\"{text}\" não foi encontrado." + note);
                        return;
                    }

                    Control? table = null;
                    Navigate($"\"{text}\"", () => table ??= new GroupedTable<AssetItem>(
                        found,
                        i => new TableRow(i.TypeName, i.Name + (i.IsModified ? " •" : ""),
                                          $"{i.File.Name} · ID {i.Container.PathId}", i.Container.Size),
                        i => Navigate(i.Name, () => BuildAsset(i)),
                        chosen => ShowExport(AssetFormats(current, chosen)),
                        () => current.Revision));
                    Status($"Encontrado em {found.Count} assets." + note);
                }, true));
        }

        // ---------- modelos 3D ----------

        private async Task ShowMesh(AssetItem item)
        {
            AssetSession current = session!;
            MeshModel model = await Task.Run(() => current.ReadMesh(item));
            Control? view = null;
            Navigate(item.Name, () => view ??= new MeshView(model, Ui.Row(
                ActionButton("Exportar GLB", () => Export(BaseName(item) + ".glb", model.SaveGlb), true),
                ActionButton("Exportar OBJ", () => Export(BaseName(item) + ".obj", model.SaveObj)))));
        }
    }
}
