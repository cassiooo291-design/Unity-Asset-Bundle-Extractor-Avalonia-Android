using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace UABEAndroid
{
    // Navegação de um ecrã de cada vez: início -> bundle -> lista de assets -> asset
    public class MainView : UserControl
    {
        private const int PreviewLimit = 20000;

        private readonly TextBlock title = new TextBlock
        {
            FontSize = 18, FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        private readonly Button backButton = new Button { Content = "←", MinWidth = 48, MinHeight = 48 };
        private readonly ContentControl page = new ContentControl();
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 6) };
        private readonly ProgressBar progress = new ProgressBar { IsIndeterminate = true, IsVisible = false };
        private readonly Stack<Func<Control>> history = new Stack<Func<Control>>();
        private readonly Stack<string> titles = new Stack<string>();

        private AssetSession? session;
        private TopLevel? topLevel;
        private bool busy;
        private bool confirmingClose;
        private bool compressBundle = true;
        private string search = "";

        public MainView()
        {
            backButton.Click += (_, _) => GoBack();

            DockPanel header = new DockPanel { Margin = new Thickness(8) };
            DockPanel.SetDock(backButton, Dock.Left);
            backButton.Margin = new Thickness(0, 0, 8, 0);
            header.Children.Add(backButton);
            header.Children.Add(title);

            DockPanel root = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(progress, Dock.Top);
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(header);
            root.Children.Add(progress);
            root.Children.Add(status);
            root.Children.Add(page);
            Content = root;

            Navigate("UABE Android", BuildHome);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            topLevel = TopLevel.GetTopLevel(this);
            if (topLevel != null)
                topLevel.BackRequested += OnBackRequested;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (topLevel != null)
                topLevel.BackRequested -= OnBackRequested;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnBackRequested(object? sender, RoutedEventArgs e)
        {
            if (history.Count > 1 || busy)
            {
                e.Handled = true;
                GoBack();
            }
        }

        // ---------- navegação ----------

        private void Navigate(string name, Func<Control> build)
        {
            history.Push(build);
            titles.Push(name);
            Refresh();
        }

        private void Refresh()
        {
            title.Text = titles.Peek();
            backButton.IsVisible = history.Count > 1;
            page.Content = history.Peek()();
        }

        private void GoBack()
        {
            if (busy || history.Count <= 1)
                return;

            // voltar ao início fecha o ficheiro
            if (history.Count == 2 && session != null)
            {
                if (session.HasUnsavedChanges && !confirmingClose)
                {
                    confirmingClose = true;
                    status.Text = "Há alterações por guardar. Toca outra vez em voltar para as descartar.";
                    return;
                }
                session.Dispose();
                session = null;
            }

            confirmingClose = false;
            status.Text = "";
            history.Pop();
            titles.Pop();
            Refresh();
        }

        // ---------- ecrãs ----------

        private Control BuildHome()
        {
            StackPanel panel = Column();
            panel.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(Text("Lê e edita bundles e ficheiros de assets do Unity. Trabalha sempre sobre cópias: os originais não são alterados."));
            panel.Children.Add(ActionButton("Abrir ficheiro", OpenFiles));
            panel.Children.Add(Text("Baseado no UABEA de nesrak1 (licença MIT)."));
            return panel;
        }

        private Control BuildBundle()
        {
            AssetSession current = session!;

            StackPanel footer = Column();
            CheckBox compress = new CheckBox { Content = "Comprimir ao guardar (LZ4)", IsChecked = compressBundle };
            compress.IsCheckedChanged += (_, _) => compressBundle = compress.IsChecked == true;
            footer.Children.Add(compress);
            footer.Children.Add(ActionButton("Guardar bundle como…", SaveBundle));

            ListBox list = MakeList<BundleEntry>(
                entry => (entry.Name + (entry.Replacement != null ? " *" : ""),
                          $"{(entry.IsSerialized ? "Assets" : "Recurso")} · {FormatSize(entry.Replacement?.LongLength ?? entry.Length)}"),
                entry => Navigate(entry.Name, () => BuildEntry(entry)));
            list.ItemsSource = current.Entries;

            DockPanel panel = new DockPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(footer);
            panel.Children.Add(list);
            return panel;
        }

        private Control BuildEntry(BundleEntry entry)
        {
            StackPanel panel = Column();
            panel.Children.Add(Text($"{entry.Name}\n{FormatSize(entry.Replacement?.LongLength ?? entry.Length)}"));

            if (entry.IsSerialized)
                panel.Children.Add(ActionButton("Ver assets", () => OpenEntry(entry)));

            panel.Children.Add(ActionButton("Exportar ficheiro", () =>
                Export(Path.GetFileName(entry.Name), path => session!.ExportEntry(entry, path))));
            panel.Children.Add(ActionButton("Substituir ficheiro", () =>
                Import(path =>
                {
                    session!.ReplaceEntry(entry, File.ReadAllBytes(path));
                })));
            return new ScrollViewer { Content = panel };
        }

        private Control BuildFileList()
        {
            ListBox list = MakeList<OpenAssetsFile>(
                file => (file.Name + (file.Changes.Count > 0 ? " *" : ""), $"{file.Changes.Count} alterações"),
                file => _ = RunBusy(() => ShowAssets(file)));
            list.ItemsSource = session!.Files.ToList();
            return list;
        }

        private Control BuildVersionPrompt(OpenAssetsFile file)
        {
            StackPanel panel = Column();
            panel.Children.Add(Text("O ficheiro não indica a versão do Unity. Escreve a versão usada pelo jogo, por exemplo 2021.3.16f1."));
            TextBox input = new TextBox { Watermark = "Versão do Unity" };
            panel.Children.Add(input);
            panel.Children.Add(ActionButton("Continuar", async () =>
            {
                string version = input.Text?.Trim() ?? "";
                if (version.Length == 0)
                    return;
                await ShowAssets(file, version, true);
            }));
            return panel;
        }

        private Control BuildAssetList(OpenAssetsFile file, List<AssetItem> items)
        {
            TextBox searchBox = new TextBox { Watermark = "Pesquisar nome, tipo ou Path ID", Text = search, Margin = new Thickness(8) };

            ListBox list = MakeList<AssetItem>(
                item => (item.Name + (item.IsModified ? " *" : ""),
                         $"{item.TypeName} · ID {item.Container.PathId} · {FormatSize(item.Container.Size)}"),
                item => Navigate(item.Name, () => BuildAsset(item)));

            void Filter()
            {
                search = searchBox.Text ?? "";
                list.ItemsSource = search.Length == 0 ? items : items.Where(i =>
                    i.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    i.TypeName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    i.Container.PathId.ToString().Contains(search)).ToList();
            }

            searchBox.TextChanged += (_, _) => Filter();
            Filter();

            DockPanel panel = new DockPanel();
            DockPanel.SetDock(searchBox, Dock.Top);
            panel.Children.Add(searchBox);

            if (!session!.IsBundle)
            {
                StackPanel footer = Column();
                footer.Children.Add(ActionButton("Guardar ficheiro como…", () =>
                    SaveAssetsFile(file)));
                DockPanel.SetDock(footer, Dock.Bottom);
                panel.Children.Add(footer);
            }

            panel.Children.Add(list);
            return panel;
        }

        private Control BuildAsset(AssetItem item)
        {
            StackPanel panel = Column();
            panel.Children.Add(Text($"{item.TypeName}\nPath ID: {item.Container.PathId}\nTamanho: {FormatSize(item.Container.Size)}" +
                                    (item.IsModified ? "\nModificado (por guardar)" : "")));

            string baseName = SafeName($"{item.Name}-{item.File.Name}-{item.Container.PathId}");

            if (item.TypeName == "TextAsset")
            {
                panel.Children.Add(ActionButton("Exportar texto", () =>
                    Export(baseName + ".txt", path => File.WriteAllBytes(path, session!.GetText(item)))));
                panel.Children.Add(ActionButton("Importar texto", () =>
                    Import(path => session!.ImportText(item, path))));
            }

            if (session!.SupportsDump(item))
            {
                panel.Children.Add(ActionButton("Exportar dump (.txt)", () =>
                    Export(baseName + "-dump.txt", path => session!.ExportDump(item, path, false))));
                panel.Children.Add(ActionButton("Exportar dump (.json)", () =>
                    Export(baseName + ".json", path => session!.ExportDump(item, path, true))));
                panel.Children.Add(ActionButton("Importar dump (.txt ou .json)", () =>
                    Import((path, name) => session!.ImportDump(item, path, name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))));
            }
            else
            {
                panel.Children.Add(Text("Os dumps deste MonoBehaviour precisam das DLL do jogo, ainda não suportadas. Usa os dados em bruto."));
            }

            panel.Children.Add(ActionButton("Exportar dados em bruto (.dat)", () =>
                Export(baseName + ".dat", path => session!.ExportRaw(item, path))));
            panel.Children.Add(ActionButton("Importar dados em bruto (.dat)", () =>
                Import(path => session!.ImportRaw(item, path))));

            if (item.TypeName == "TextAsset")
            {
                try
                {
                    byte[] data = session!.GetText(item);
                    string preview = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, PreviewLimit));
                    panel.Children.Add(new SelectableTextBlock { Text = preview, TextWrapping = TextWrapping.Wrap });
                }
                catch (Exception ex)
                {
                    panel.Children.Add(Text("Sem pré-visualização: " + ex.Message));
                }
            }

            return new ScrollViewer { Content = panel };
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

            session?.Dispose();
            session = null;

            string directory = Path.Combine(App.WorkDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            List<string> paths = new List<string>();
            foreach (IStorageFile file in picked)
            {
                string path = Path.Combine(directory, SafeName(file.Name));
                await CopyFromStorage(file, path);
                paths.Add(path);
            }

            AssetSession opened = new AssetSession(directory);
            try
            {
                await Task.Run(() => opened.Open(paths));
            }
            catch
            {
                opened.Dispose();
                throw;
            }

            session = opened;
            search = "";

            if (opened.IsBundle)
                Navigate(opened.BundleName, BuildBundle);
            else if (opened.Files.Count > 1)
                Navigate("Ficheiros", BuildFileList);
            else
                await ShowAssets(opened.Files[0]);
        }

        private async Task OpenEntry(BundleEntry entry)
        {
            OpenAssetsFile? file = await Task.Run(() => session!.OpenEntry(entry));
            if (file == null)
            {
                status.Text = "Este item não é um ficheiro de assets.";
                return;
            }
            search = "";
            await ShowAssets(file);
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
                {
                    history.Pop();
                    titles.Pop();
                }
                Navigate(file.Name, () => BuildAssetList(file, items));
                status.Text = $"{items.Count} assets";
            }
            catch (Exception ex)
            {
                status.Text = "Erro: " + ex.Message;
            }
        }

        private async Task SaveBundle()
        {
            AssetSession current = session!;
            bool compress = compressBundle;
            if (await Export(current.BundleName, path => current.SaveBundle(path, compress)))
                current.MarkSaved();
        }

        private async Task SaveAssetsFile(OpenAssetsFile file)
        {
            AssetSession current = session!;
            if (await Export(file.Name, path => current.SaveAssetsFile(file, path)))
            {
                // com vários ficheiros abertos, só fica tudo guardado se houver um único alterado
                if (current.Files.Count(f => f.Changes.Count > 0) <= 1)
                    current.MarkSaved();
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

                IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
                IStorageFile? target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Guardar como",
                    SuggestedFileName = suggestedName
                });
                if (target == null)
                    return false;

                await using (Stream output = await target.OpenWriteAsync())
                await using (FileStream input = File.OpenRead(temp))
                {
                    await input.CopyToAsync(output);
                }

                status.Text = "Guardado: " + target.Name;
                return true;
            }
            finally
            {
                File.Delete(temp);
            }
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
                status.Text = "Importado. Falta guardar o ficheiro.";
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

        // ---------- componentes ----------

        private Button ActionButton(string text, Func<Task> action)
        {
            Button button = new Button
            {
                Content = text, MinHeight = 48,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            button.Click += async (_, _) => await RunBusy(action);
            return button;
        }

        private async Task RunBusy(Func<Task> action)
        {
            if (busy)
                return;
            SetBusy(true);
            confirmingClose = false;
            status.Text = "";
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                status.Text = "Erro: " + ex.Message;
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

        private ListBox MakeList<T>(Func<T, (string, string)> describe, Action<T> open) where T : class
        {
            ListBox list = new ListBox();
            list.ItemTemplate = new FuncDataTemplate<T>((item, _) =>
            {
                if (item == null)
                    return new Panel();

                (string main, string detail) = describe(item);
                StackPanel row = new StackPanel { Background = Brushes.Transparent, MinHeight = 48 };
                row.Children.Add(new TextBlock { Text = main, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(new TextBlock { Text = detail, FontSize = 12, Opacity = 0.7 });
                row.Tapped += (_, _) =>
                {
                    if (busy)
                        return;
                    confirmingClose = false;
                    status.Text = "";
                    open(item);
                };
                return row;
            });
            return list;
        }

        private static StackPanel Column() => new StackPanel { Spacing = 10, Margin = new Thickness(12) };

        private static TextBlock Text(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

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

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:0.#} KB";
            return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        }
    }
}
