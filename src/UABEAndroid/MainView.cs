using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace UABEAndroid
{
    // Navegação de um ecrã de cada vez: início -> bundle -> tabelas de assets -> asset
    public partial class MainView : UserControl
    {
        private const int PreviewLimit = 20000;

        private sealed record Screen(string Title, Func<Control> Build);

        // um formato de exportação: escreve para o caminho dado e devolve o nome final
        private sealed record ExportJob(string BaseName, Func<string, string> Write);

        private sealed record ExportFormat(string Label, IReadOnlyList<ExportJob> Jobs);

        private readonly TextBlock title = Ui.OneLine("", 18);
        private readonly Button backButton = Ui.Button("←");
        private readonly ContentControl page = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        private readonly TextBlock status = Ui.Text("", 13);
        private readonly Border statusBar;
        private readonly ProgressBar progress = new ProgressBar
        {
            IsIndeterminate = true, IsVisible = false, Foreground = Ui.Accent, MinHeight = 3
        };
        private readonly Stack<Screen> history = new Stack<Screen>();

        private AssetSession? session;
        private TopLevel? topLevel;
        private Bitmap? preview;
        private bool busy;
        private bool compressBundle = true;
        // a lista de assets de cada ficheiro aberto, para lhe acrescentar cópias e itens novos
        private readonly Dictionary<OpenAssetsFile, List<AssetItem>> openLists = new Dictionary<OpenAssetsFile, List<AssetItem>>();
        private Control? containerPage;

        public MainView()
        {
            Background = Ui.Background;
            backButton.FontSize = 20;
            backButton.Click += (_, _) => GoBack();

            title.FontWeight = FontWeight.Bold;
            title.VerticalAlignment = VerticalAlignment.Center;

            DockPanel header = new DockPanel { Margin = new Thickness(12, 8), MinHeight = 48 };
            DockPanel.SetDock(backButton, Dock.Left);
            backButton.Margin = new Thickness(0, 0, 12, 0);
            header.Children.Add(backButton);
            header.Children.Add(title);
            Border headerBar = new Border
            {
                Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = header
            };

            statusBar = new Border { Background = Ui.Raised, Padding = new Thickness(14, 8), Child = status, IsVisible = false };

            DockPanel root = new DockPanel();
            DockPanel.SetDock(headerBar, Dock.Top);
            DockPanel.SetDock(progress, Dock.Top);
            DockPanel.SetDock(statusBar, Dock.Bottom);
            root.Children.Add(headerBar);
            root.Children.Add(progress);
            root.Children.Add(statusBar);
            root.Children.Add(page);
            Content = root;

            Navigate("UABE Android", BuildHome);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
            {
                topLevel.Background = Ui.Background;
                topLevel.BackRequested += OnBackRequested;
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (topLevel != null)
                topLevel.BackRequested -= OnBackRequested;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnBackRequested(object? sender, RoutedEventArgs e)
        {
            if (history.Count > 1 || busy || page.Content is ISelectable { Selecting: true })
            {
                e.Handled = true;
                GoBack();
            }
        }

        // ---------- navegação ----------

        private void Status(string text)
        {
            status.Text = text;
            statusBar.IsVisible = text.Length > 0;
        }

        private void Navigate(string name, Func<Control> build)
        {
            history.Push(new Screen(name, build));
            Refresh();
        }

        private void Refresh()
        {
            Screen screen = history.Peek();
            title.Text = screen.Title;
            backButton.IsVisible = history.Count > 1;
            page.Content = null;
            preview?.Dispose();
            preview = null;
            page.Content = screen.Build();
        }

        private void GoBack()
        {
            if (busy)
                return;

            if (page.Content is ISelectable { Selecting: true } table)
            {
                table.StopSelecting();
                return;
            }

            if (history.Count <= 1)
                return;

            // voltar ao início fecha o ficheiro
            if (history.Count == 2 && session != null)
            {
                if (session.HasUnsavedChanges)
                {
                    Status("");
                    Navigate("Alterações por guardar", BuildDiscardPrompt);
                    return;
                }
                CloseSession();
            }

            Status("");
            history.Pop();
            Refresh();
        }

        private void CloseSession()
        {
            session?.Dispose();
            session = null;
            openLists.Clear();
            containerPage = null;
        }

        private Control BuildDiscardPrompt()
        {
            Button stay = Ui.Button("Continuar a editar", true);
            stay.Click += (_, _) => GoBack();
            Button discard = Ui.Button("Fechar sem guardar");
            discard.Click += (_, _) =>
            {
                CloseSession();
                while (history.Count > 1)
                    history.Pop();
                Status("");
                Refresh();
            };
            return Ui.Page(
                Ui.Card(Ui.Text("Fizeste alterações que ainda não foram guardadas. Se fechares agora, perdem-se. " +
                                "Para guardar, continua e usa o botão \"Guardar\".")),
                stay, discard);
        }

        // ---------- ecrãs ----------

        private Control BuildHome()
        {
            StackPanel intro = Ui.Column(8);
            intro.Children.Add(Ui.Text("UABE Android", 28, true));
            intro.Children.Add(Ui.Text("Explora e edita bundles e ficheiros de assets do Unity. Os originais nunca são alterados.", 14, false, Ui.Muted));

            StackPanel kinds = Ui.Column(10);
            foreach ((string type, string label) in new[]
                     {
                         ("Texture2D", "Imagens: ver, exportar e substituir por PNG"),
                         ("Mesh", "Modelos 3D: ver e exportar em GLB ou OBJ"),
                         ("TextAsset", "Texto e fontes: exportar e substituir"),
                         ("AudioClip", "Áudio e vídeo: exportar"),
                         ("Assets", "Duplicar, adicionar e pesquisar no conteúdo"),
                         ("Tabelas", "Editor de tabelas: editar, copiar e acrescentar linhas")
                     })
            {
                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                row.Children.Add(Ui.Badge(type));
                TextBlock text = Ui.Text(label, 14);
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                kinds.Children.Add(row);
            }

            return Ui.Page(Ui.Card(intro), ActionButton("Abrir ficheiro", OpenFiles, true),
                           ActionButton("Carregar DLL do jogo (classes e campos)", LoadAssembly),
                           Ui.Card(kinds),
                           Ui.Text("Baseado no UABEA de nesrak1 (licença MIT).", 12, false, Ui.Muted));
        }

        private Control BuildContainer()
        {
            AssetSession current = session!;

            StackPanel panel = Ui.Column(8);
            Button search = PageButton("Pesquisar conteúdo", "Pesquisar no conteúdo", BuildSearch);
            List<BundleEntry> entries = current.Entries.ToList();
            if (current.IsBundle)
            {
                CheckBox compress = new CheckBox { Content = "Comprimir ao guardar (LZ4)", IsChecked = compressBundle };
                compress.IsCheckedChanged += (_, _) => compressBundle = compress.IsChecked == true;
                panel.Children.Add(Ui.Row(search, ActionButton("Adicionar ficheiro", AddBundleFile)));
                panel.Children.Add(compress);
                panel.Children.Add(ActionButton("Guardar bundle como…", SaveBundle, true));
            }
            else
            {
                panel.Children.Add(search);
                // ficheiros soltos: os de assets aparecem ao lado dos recursos
                entries.InsertRange(0, current.Files.Select(f => new BundleEntry
                {
                    Name = f.Name, IsSerialized = true, Length = new FileInfo(f.Instance.path).Length
                }));
            }

            Control footer = new Border { Background = Ui.Surface, Padding = new Thickness(12), Child = panel };
            Control files = new GroupedTable<BundleEntry>(
                entries,
                entry => new TableRow(EntryGroup(entry), entry.Name + (entry.Replacement != null ? " •" : ""),
                                      entry.IsSerialized ? "Ficheiro de assets" : entry.IsResource ? "Recurso" : "Outro",
                                      entry.CurrentLength),
                entry =>
                {
                    if (!current.IsBundle && entry.IsSerialized)
                    {
                        OpenAssetsFile file = current.Files.First(f => f.Name == entry.Name);
                        _ = RunBusy(() => ShowAssets(file));
                    }
                    else
                    {
                        Navigate(entry.Name, () => BuildEntry(entry));
                    }
                },
                chosen => ShowExport(new[]
                {
                    new ExportFormat("Ficheiros originais", chosen.Select(entry => new ExportJob(
                        SafeName(entry.Name),
                        path =>
                        {
                            if (!current.IsBundle && entry.IsSerialized)
                                File.Copy(current.Files.First(f => f.Name == entry.Name).Instance.path, path, true);
                            else
                                current.ExportEntry(entry, path);
                            return SafeName(entry.Name);
                        })).ToList())
                }),
                () => current.Revision,
                footer);
            return new TabbedPage(("Ficheiros", () => files), ("Tabelas", BuildTablesTab));
        }

        private static string EntryGroup(BundleEntry entry)
        {
            if (entry.IsSerialized)
                return "Assets";
            if (entry.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase))
                return "Recursos de imagem (.resS)";
            if (entry.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                return "Recursos de áudio e vídeo (.resource)";
            return "Outros ficheiros";
        }

        private Control BuildEntry(BundleEntry entry)
        {
            StackPanel info = Ui.Column(6);
            info.Children.Add(Ui.Badge(EntryGroup(entry)));
            info.Children.Add(Ui.Text(entry.Name, 15, true));
            info.Children.Add(Ui.Text($"{Ui.FormatSize(entry.CurrentLength)}{(entry.Replacement != null ? " · substituído (por guardar)" : "")}", 13, false, Ui.Muted));

            List<Control> controls = new List<Control> { Ui.Card(info) };

            if (entry.IsSerialized)
                controls.Add(ActionButton("Ver assets", () => OpenEntry(entry), true));
            if (entry.IsResource)
                controls.Add(ActionButton("Abrir recurso", () => OpenResource(entry), true));

            controls.Add(ActionButton("Exportar ficheiro", () =>
                Export(SafeName(entry.Name), path => session!.ExportEntry(entry, path))));
            if (session!.IsBundle)
            {
                if (session.Files.Any(f => f.Entry == entry && f.Changes.Count > 0))
                {
                    controls.Add(Ui.Text("Atenção: substituir o ficheiro inteiro apaga as alterações que fizeste aos assets dele.",
                                         13, false, Ui.Muted));
                }
                controls.Add(ActionButton("Substituir ficheiro", () =>
                    Import(path => session!.ReplaceEntry(entry, File.ReadAllBytes(path)))));
            }
            return Ui.Page(controls.ToArray());
        }

        private Control BuildVersionPrompt(OpenAssetsFile file)
        {
            TextBox input = new TextBox { Watermark = "Versão do Unity", MinHeight = 48 };
            return Ui.Page(
                Ui.Card(Ui.Text("O ficheiro não indica a versão do Unity. Escreve a versão usada pelo jogo, por exemplo 2021.3.16f1.")),
                input,
                ActionButton("Continuar", async () =>
                {
                    string version = input.Text?.Trim() ?? "";
                    if (version.Length > 0)
                        await ShowAssets(file, version, true);
                }, true));
        }

        private Control BuildAssetTable(OpenAssetsFile file, List<AssetItem> items)
        {
            AssetSession current = session!;
            StackPanel panel = Ui.Column(8);
            panel.Children.Add(Ui.Row(
                ActionButton("Adicionar", () => AddAsset(file)),
                PageButton("Pesquisar conteúdo", "Pesquisar no conteúdo", BuildSearch)));
            if (!current.IsBundle)
                panel.Children.Add(ActionButton("Guardar ficheiro como…", () => SaveAssetsFile(file), true));

            return new GroupedTable<AssetItem>(
                items,
                item => new TableRow(item.TypeName, item.Name + (item.IsModified ? " •" : ""),
                                     $"ID {item.Container.PathId}", item.Container.Size),
                item => Navigate(item.Name, () => BuildAsset(item)),
                chosen => ShowExport(AssetFormats(current, chosen)),
                () => current.Revision,
                new Border { Background = Ui.Surface, Padding = new Thickness(12), Child = panel });
        }

        private static List<ExportFormat> AssetFormats(AssetSession current, IReadOnlyList<AssetItem> chosen)
        {
            List<ExportFormat> formats = new List<ExportFormat>
            {
                new ExportFormat("Convertido (PNG, GLB, áudio, vídeo, texto, fontes; resto em .dat)",
                    chosen.Select(i => new ExportJob(BaseName(i), path => $"{BaseName(i)}.{current.ExportConverted(i, path)}")).ToList()),
                new ExportFormat("Dump de texto (.txt)", chosen.Select(i => DumpJob(current, i, false)).ToList()),
                new ExportFormat("Dump JSON (.json)", chosen.Select(i => DumpJob(current, i, true)).ToList()),
                new ExportFormat("Dados em bruto (.dat)", chosen.Select(i => new ExportJob(BaseName(i), path =>
                {
                    current.ExportRaw(i, path);
                    return BaseName(i) + ".dat";
                })).ToList())
            };

            List<AssetItem> meshes = chosen.Where(i => i.TypeName == "Mesh").ToList();
            if (meshes.Count > 0)
            {
                formats.Insert(1, new ExportFormat($"Só os modelos 3D, em OBJ ({meshes.Count})",
                    meshes.Select(i => new ExportJob(BaseName(i), path =>
                    {
                        current.ReadMesh(i).SaveObj(path);
                        return BaseName(i) + ".obj";
                    })).ToList()));
            }
            return formats;
        }

        private static string BaseName(AssetItem item) => SafeName($"{item.Name}-{item.File.Name}-{item.Container.PathId}");

        private static ExportJob DumpJob(AssetSession current, AssetItem item, bool json)
        {
            return new ExportJob(BaseName(item), path =>
            {
                if (!current.SupportsDump(item))
                    throw new NotSupportedException("dump não suportado neste MonoBehaviour");
                current.ExportDump(item, path, json);
                return BaseName(item) + (json ? ".json" : "-dump.txt");
            });
        }

        private Control BuildResourceTable(List<ResourceUse> uses)
        {
            AssetSession current = session!;
            return new GroupedTable<ResourceUse>(
                uses,
                use => new TableRow(use.Item.TypeName, use.Item.Name,
                                    $"ID {use.Item.Container.PathId} · posição {use.Resource.Offset}", use.Resource.Size),
                use => Navigate(use.Item.Name, () => BuildAsset(use.Item)),
                chosen => ShowExport(new[]
                {
                    new ExportFormat("Convertido (PNG, áudio, vídeo)", chosen.Select(u => new ExportJob(
                        BaseName(u.Item), path => $"{BaseName(u.Item)}.{current.ExportConverted(u.Item, path)}")).ToList()),
                    new ExportFormat("Dados do recurso em bruto (.bin)", chosen.Select(u => new ExportJob(
                        BaseName(u.Item), path =>
                        {
                            current.ExportResource(u, path);
                            return BaseName(u.Item) + ".bin";
                        })).ToList())
                }),
                () => current.Revision);
        }

        private Control BuildAsset(AssetItem item)
        {
            AssetSession current = session!;
            current.Sync(item);
            string baseName = BaseName(item);

            StackPanel info = Ui.Column(6);
            StackPanel kind = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            kind.Children.Add(Ui.Badge(item.TypeName));
            TextBlock typeText = Ui.Text(item.TypeName, 15, true);
            typeText.VerticalAlignment = VerticalAlignment.Center;
            kind.Children.Add(typeText);
            info.Children.Add(kind);
            info.Children.Add(Ui.Text(item.Name, 15));
            info.Children.Add(Ui.Text($"ID {item.Container.PathId} · {Ui.FormatSize(item.Container.Size)} · {item.File.Name}" +
                                      (item.IsModified ? "\nModificado (por guardar)" : ""), 12, false, Ui.Muted));

            List<Control> controls = new List<Control> { Ui.Card(info) };

            if (item.TypeName == "Texture2D")
            {
                ContentControl holder = new ContentControl
                {
                    Content = Ui.Text("A carregar a imagem…", 13, false, Ui.Muted),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                controls.Add(Ui.Card(holder));
                controls.Add(ActionButton("Exportar imagem (.png)", () => ExportConverted(item), true));
                controls.Add(ActionButton("Substituir por imagem (PNG, JPG…)", () => Replace(item)));
                // só depois de o ecrã estar montado, para o carregamento bloquear outras ações
                Dispatcher.UIThread.Post(() => _ = LoadPreview(item, holder), DispatcherPriority.Background);
            }
            else if (item.TypeName == "AudioClip")
            {
                controls.Add(ActionButton("Exportar áudio", () => ExportConverted(item), true));
            }
            else if (item.TypeName == "VideoClip")
            {
                controls.Add(ActionButton("Exportar vídeo", () => ExportConverted(item), true));
            }
            else if (item.TypeName == "TextAsset")
            {
                controls.Add(ActionButton("Exportar texto", () => ExportConverted(item), true));
                controls.Add(ActionButton("Substituir texto", () => Replace(item)));
                try
                {
                    byte[] data = current.GetText(item);
                    string text = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, PreviewLimit));
                    controls.Add(Ui.Card(new SelectableTextBlock
                    {
                        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Foreground, FontSize = 13
                    }));
                }
                catch (Exception ex)
                {
                    controls.Add(Ui.Text("Sem pré-visualização: " + ex.Message));
                }
            }

            else if (item.TypeName == "Font")
            {
                controls.Add(ActionButton("Exportar fonte", () => ExportConverted(item), true));
                controls.Add(ActionButton("Substituir fonte (TTF/OTF)", () => Replace(item)));
            }
            else if (item.TypeName == "Mesh")
            {
                controls.Add(ActionButton("Ver modelo 3D", () => ShowMesh(item), true));
                controls.Add(ActionButton("Importar modelo (.obj ou .glb)", () => ImportMesh(item)));
                controls.Add(ActionButton("Exportar modelo (.glb)", () => ExportConverted(item)));
                controls.Add(ActionButton("Exportar modelo (.obj)", () =>
                    Export(baseName + ".obj", path => current.ReadMesh(item).SaveObj(path))));
            }

            controls.Add(PageButton("Duplicar", "Duplicar", () => BuildDuplicate(item)));
            controls.Add(PageButton("Onde é usado?", "Onde é usado", () => BuildReferences(item)));
            if (item.TypeName == "TextAsset")
                controls.Add(ActionButton("Abrir como tabela", () => OpenTable(item)));

            controls.Add(Ui.Text("AVANÇADO", 11, true, Ui.Muted));
            if (current.SupportsDump(item))
            {
                controls.Add(ActionButton("Exportar dump (.txt)", () =>
                    Export(baseName + "-dump.txt", path => current.ExportDump(item, path, false))));
                controls.Add(ActionButton("Exportar dump (.json)", () =>
                    Export(baseName + ".json", path => current.ExportDump(item, path, true))));
                controls.Add(ActionButton("Importar dump (.txt ou .json)", () =>
                    Import((path, name) => current.ImportDump(item, path, name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))));
            }
            else
            {
                controls.Add(Ui.Text("Os dumps deste MonoBehaviour precisam das DLL do jogo, ainda não suportadas. Usa os dados em bruto.", 13, false, Ui.Muted));
            }

            controls.Add(ActionButton("Exportar dados em bruto (.dat)", () =>
                Export(baseName + ".dat", path => current.ExportRaw(item, path))));
            controls.Add(ActionButton("Importar dados em bruto (.dat)", () => Replace(item, true)));

            return Ui.Page(controls.ToArray());
        }

        private async Task LoadPreview(AssetItem item, ContentControl holder)
        {
            AssetSession? current = session;
            // o utilizador pode já ter saído deste ecrã
            if (current == null || busy || holder.Parent == null)
                return;

            // não usa RunBusy para não apagar a mensagem do ecrã
            SetBusy(true);
            try
            {
                (PixelImage image, string description) = await Task.Run(() =>
                {
                    PixelImage full = current.DecodeTexture(item, out string text);
                    // a pré-visualização não precisa de mais de 1024 pixéis
                    double scale = Math.Min(1.0, 1024.0 / Math.Max(full.Width, full.Height));
                    PixelImage small = full.Resize(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
                    return (small, text);
                });
                Bitmap bitmap = Ui.ToBitmap(image);
                preview?.Dispose();
                preview = bitmap;

                StackPanel panel = Ui.Column(8);
                panel.Children.Add(new Image { Source = bitmap, MaxHeight = 360, Stretch = Stretch.Uniform });
                panel.Children.Add(Ui.Text(description, 12, false, Ui.Muted));
                holder.Content = panel;
            }
            catch (Exception ex)
            {
                holder.Content = Ui.Text("Sem pré-visualização: " + ex.Message, 13, false, Ui.Muted);
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ---------- exportação em lote ----------

        private void ShowExport(IReadOnlyList<ExportFormat> formats)
        {
            Status("");
            int count = formats[0].Jobs.Count;
            Navigate($"Exportar {count} {(count == 1 ? "item" : "itens")}", () =>
            {
                int chosen = 0;
                StackPanel options = Ui.Column(4);
                options.Children.Add(Ui.Text("FORMATO", 11, true, Ui.Muted));
                for (int i = 0; i < formats.Count; i++)
                {
                    int index = i;
                    RadioButton option = new RadioButton
                    {
                        Content = Ui.Text(formats[i].Label, 14), IsChecked = i == 0, GroupName = "formato", MinHeight = 44
                    };
                    option.IsCheckedChanged += (_, _) =>
                    {
                        if (option.IsChecked == true)
                            chosen = index;
                    };
                    options.Children.Add(option);
                }

                return Ui.Page(
                    Ui.Card(options),
                    ActionButton("Guardar numa pasta", () => ExportToFolder(formats[chosen].Jobs), true),
                    ActionButton("Guardar num ficheiro ZIP", () => ExportToZip(formats[chosen].Jobs)),
                    Ui.Text("Se o Android não deixar escolher a pasta, usa o ZIP ou cria uma pasta nova.", 12, false, Ui.Muted));
            });
        }

        private async Task ExportToFolder(IReadOnlyList<ExportJob> jobs)
        {
            IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Escolher pasta de destino"
            });
            if (folders.Count == 0)
                return;

            await RunJobs(jobs, async (temp, name) =>
            {
                IStorageFile target = await folders[0].CreateFileAsync(name)
                    ?? throw new IOException("não foi possível criar o ficheiro");
                await CopyToStorage(temp, target);
            });
        }

        private async Task ExportToZip(IReadOnlyList<ExportJob> jobs)
        {
            string zipPath = TempPath();
            try
            {
                string summary;
                int saved;
                using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    (saved, summary) = await RunJobs(jobs, (temp, name) =>
                    {
                        string unique = name;
                        for (int n = 2; !names.Add(unique); n++)
                            unique = $"{n}-{name}";
                        return Task.Run(() => { zip.CreateEntryFromFile(temp, unique); });
                    });
                }

                if (saved == 0)
                    return;

                if (await SaveTemp(zipPath, "exportacao.zip"))
                    Status(summary);
            }
            finally
            {
                File.Delete(zipPath);
            }
        }

        // Um erro num item não interrompe os restantes.
        private async Task<(int, string)> RunJobs(IReadOnlyList<ExportJob> jobs, Func<string, string, Task> store)
        {
            int saved = 0;
            List<string> errors = new List<string>();
            for (int i = 0; i < jobs.Count; i++)
            {
                Status($"A exportar {i + 1} de {jobs.Count}…");
                string temp = TempPath();
                try
                {
                    ExportJob job = jobs[i];
                    string name = await Task.Run(() => job.Write(temp));
                    await store(temp, name);
                    saved++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{jobs[i].BaseName}: {ex.Message}");
                }
                finally
                {
                    File.Delete(temp);
                }
            }

            string summary = $"{saved} de {jobs.Count} exportados.";
            if (errors.Count > 0)
                summary += $" {errors.Count} com erro:\n" + string.Join("\n", errors.Take(4));
            Status(summary);
            return (saved, summary);
        }

        // ---------- ações ----------

        private async Task OpenFiles()
        {
            IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            IReadOnlyList<IStorageFile> picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Abrir bundle ou ficheiros de assets",
                AllowMultiple = true
            });
            if (picked.Count == 0)
                return;

            CloseSession();

            string directory = Path.Combine(App.WorkDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            AssetSession opened = new AssetSession(directory, App.ClassDataPath);
            try
            {
                long total = 0;
                foreach (IStorageFile file in picked)
                    total += (long)((await file.GetBasicPropertiesAsync()).Size ?? 0);
                opened.EnsureSpace(total);

                await CopyAndOpen(opened, picked, directory);
            }
            catch
            {
                opened.Dispose();
                throw;
            }

            session = opened;

            if (opened.IsBundle || opened.Files.Count > 1 || opened.Entries.Count > 0)
            {
                // a mesma tabela é reutilizada, para manter a pesquisa e a posição
                containerPage = null;
                Navigate(opened.IsBundle ? opened.BundleName : "Ficheiros", () => containerPage ??= BuildContainer());
            }
            else
            {
                await ShowAssets(opened.Files[0]);
            }
        }

        private async Task CopyAndOpen(AssetSession opened, IReadOnlyList<IStorageFile> picked, string directory)
        {
            List<string> paths = new List<string>();
            foreach (IStorageFile file in picked)
            {
                string path = Path.Combine(directory, SafeName(file.Name));
                await CopyFromStorage(file, path);
                paths.Add(path);
            }

            await Task.Run(() => opened.Open(paths));
        }

        private async Task OpenEntry(BundleEntry entry)
        {
            AssetSession current = session!;
            OpenAssetsFile? file = await Task.Run(() => current.OpenEntry(entry));
            if (file == null)
            {
                Status("Este item não é um ficheiro de assets.");
                return;
            }
            await ShowAssets(file);
        }

        private async Task OpenResource(BundleEntry entry)
        {
            AssetSession current = session!;
            Status("A procurar o conteúdo do recurso…");
            int unreadable = 0;
            List<ResourceUse> uses = await Task.Run(() => current.FindResourceUses(entry, out unreadable));

            string note = unreadable > 0
                ? $" {unreadable} não puderam ser lidos (se faltar a versão do Unity, abre primeiro o ficheiro de assets)."
                : "";
            if (uses.Count == 0)
            {
                Status("Nenhum asset aberto aponta para este recurso." + note);
                return;
            }

            Control? table = null;
            Navigate(entry.Name, () => table ??= BuildResourceTable(uses));
            Status($"{uses.Count} itens neste recurso." + note);
        }

        private async Task ShowAssets(OpenAssetsFile file, string? version = null, bool replacePage = false)
        {
            AssetSession current = session!;
            if (version == null && current.NeedsUnityVersion(file))
            {
                Navigate("Versão do Unity", () => BuildVersionPrompt(file));
                return;
            }

            try
            {
                List<AssetItem> items = await Task.Run(() => current.ListAssets(file, version));
                if (replacePage)
                    history.Pop();
                openLists[file] = items;
                // a mesma tabela é reutilizada, para manter a pesquisa e a posição
                Control? table = null;
                Navigate(file.Name, () => table ??= BuildAssetTable(file, items));
                Status($"{items.Count} assets");
            }
            catch (Exception ex)
            {
                file.UnityVersionOverride = null;
                Status("Erro: " + ex.Message);
            }
        }

        private async Task SaveBundle()
        {
            AssetSession current = session!;
            bool compress = compressBundle;
            if (await Export(current.BundleName, path => current.SaveBundle(path, compress)))
            {
                foreach (OpenAssetsFile file in current.Files)
                    file.Dirty = false;
                current.MarkSaved();
            }
        }

        private async Task SaveAssetsFile(OpenAssetsFile file)
        {
            AssetSession current = session!;
            if (await Export(file.Name, path => current.SaveAssetsFile(file, path)))
            {
                file.Dirty = false;
                if (current.Files.All(f => !f.Dirty))
                    current.MarkSaved();
            }
        }

        private async Task ExportConverted(AssetItem item)
        {
            AssetSession current = session!;
            string temp = TempPath();
            try
            {
                string extension = await Task.Run(() => current.ExportConverted(item, temp));
                await SaveTemp(temp, $"{BaseName(item)}.{extension}");
            }
            finally
            {
                File.Delete(temp);
            }
        }

        // Gera primeiro um ficheiro temporário e só depois pede o destino,
        // para que um erro não deixe um ficheiro incompleto no telemóvel.
        private async Task<bool> Export(string suggestedName, Action<string> write)
        {
            string temp = TempPath();
            try
            {
                await Task.Run(() => write(temp));
                return await SaveTemp(temp, suggestedName);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        private async Task<bool> SaveTemp(string temp, string suggestedName)
        {
            IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            IStorageFile? target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Guardar como",
                SuggestedFileName = suggestedName
            });
            if (target == null)
                return false;

            await CopyToStorage(temp, target);
            Status("Guardado e confirmado: " + target.Name);
            return true;
        }

        // Escreve no destino e volta a lê-lo, para confirmar que ficou igual.
        private static async Task CopyToStorage(string path, IStorageFile target)
        {
            await using (Stream output = await target.OpenWriteAsync())
            await using (FileStream input = File.OpenRead(path))
            {
                await input.CopyToAsync(output);
            }

            byte[] expected, written;
            await using (FileStream input = File.OpenRead(path))
                expected = await SHA256.HashDataAsync(input);
            await using (Stream saved = await target.OpenReadAsync())
                written = await SHA256.HashDataAsync(saved);
            if (!expected.AsSpan().SequenceEqual(written))
                throw new IOException("o ficheiro guardado não ficou igual. Guarda com outro nome ou noutra pasta.");
        }

        private Task Import(Action<string> apply)
        {
            return Import((path, _) => apply(path));
        }

        private async Task Import(Action<string, string> apply)
        {
            IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            IReadOnlyList<IStorageFile> picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Escolher ficheiro a importar"
            });
            if (picked.Count == 0)
                return;

            string temp = TempPath();
            try
            {
                await CopyFromStorage(picked[0], temp);
                string name = picked[0].Name;
                await Task.Run(() => apply(temp, name));
                Refresh();
                Status("Importado. Falta guardar o ficheiro.");
            }
            finally
            {
                File.Delete(temp);
            }
        }

        private static async Task CopyFromStorage(IStorageFile file, string path)
        {
            await using Stream input = await file.OpenReadAsync();
            await using FileStream output = File.Create(path);
            await input.CopyToAsync(output);
        }

        // ---------- auxiliares ----------

        private Button ActionButton(string text, Func<Task> action, bool primary = false)
        {
            Button button = Ui.Button(text, primary);
            button.Click += async (_, _) => await RunBusy(action);
            return button;
        }

        private async Task RunBusy(Func<Task> action)
        {
            if (busy)
                return;
            SetBusy(true);
            Status("");
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Status("Erro: " + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            progress.IsVisible = value;
            page.IsEnabled = !value;
        }

        private static string TempPath()
        {
            Directory.CreateDirectory(App.WorkDirectory);
            return Path.Combine(App.WorkDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        }

        private static string SafeName(string name)
        {
            char[] invalid = { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0' };
            string safe = string.Join("_", name.Split(invalid));
            if (safe.Length > 120)
                safe = safe.Substring(safe.Length - 120);
            return safe.Trim('.').Length == 0 ? "ficheiro" : safe;
        }
    }
}
