using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace UABEAndroid
{
    // Duas abas no mesmo ecrã: ficheiros e tabelas.
    public class TabbedPage : DockPanel, ISelectable
    {
        private readonly (string Title, Func<Control> Build)[] tabs;
        private readonly Control?[] built;
        private readonly ContentControl body = new ContentControl
        {
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch
        };
        private readonly Border bar = new Border { Padding = new Thickness(12, 8, 12, 4) };

        public TabbedPage(params (string Title, Func<Control> Build)[] tabs)
        {
            this.tabs = tabs;
            built = new Control?[tabs.Length];
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            Children.Add(body);
            Show(0);
        }

        public bool Selecting => body.Content is ISelectable { Selecting: true };

        public void StopSelecting() => (body.Content as ISelectable)?.StopSelecting();

        private void Show(int index)
        {
            Button[] buttons = new Button[tabs.Length];
            for (int i = 0; i < tabs.Length; i++)
            {
                int tab = i;
                buttons[i] = Ui.Button(tabs[i].Title, i == index);
                buttons[i].Click += (_, _) => Show(tab);
            }
            bar.Child = Ui.Row(buttons);
            body.Content = built[index] ??= tabs[index].Build();
        }
    }

    // Tabelas do jogo, referências, importação de modelos e classes das DLL.
    public partial class MainView
    {
        private GameAssembly? gameAssembly;

        // ---------- aba de tabelas ----------

        private Control BuildTablesTab()
        {
            AssetSession current = session!;
            ContentControl holder = new ContentControl
            {
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                Content = Ui.Page(Ui.Text("A procurar tabelas…", 14, false, Ui.Muted))
            };

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    List<AssetItem> texts = await Task.Run(() => current.ListTextAssets());
                    if (session != current)
                        return;
                    if (texts.Count == 0)
                    {
                        holder.Content = Ui.Page(Ui.Card(Ui.Text(
                            "Não há tabelas (TextAsset) neste ficheiro. Abre um bundle com dados do jogo, como o gamedata.", 14)));
                        return;
                    }

                    holder.Content = new GroupedTable<AssetItem>(
                        texts,
                        i => new TableRow("Tabelas", i.Name + (i.IsModified ? " •" : ""),
                                          $"{i.File.Name} · ID {i.Container.PathId}", i.Container.Size),
                        i => _ = RunBusy(() => OpenTable(i)),
                        chosen => ShowExport(AssetFormats(current, chosen)),
                        () => current.Revision);
                }
                catch (Exception ex)
                {
                    holder.Content = Ui.Page(Ui.Text("Erro: " + ex.Message));
                }
            }, DispatcherPriority.Background);
            return holder;
        }

        private async Task OpenTable(AssetItem item)
        {
            AssetSession current = session!;
            TableModel? table = await Task.Run(() => current.LoadTable(item));
            if (table == null)
            {
                // binária sem colunas conhecidas: editor de bytes
                byte[] data = await Task.Run(() => current.GetText(item));
                Control? hexScreen = null;
                HexEditorView? hex = null;
                Status("Tabela binária: abre-se o editor de bytes (procurar, ir para, alterar bytes, substituir texto).");
                Navigate(item.Name, () =>
                {
                    if (hexScreen == null)
                        hexScreen = BuildHexScreen(item, data, out hex);
                    hex!.Reload();
                    return hexScreen;
                });
                return;
            }
            // o ecrã guarda-se para não perder a posição ao voltar do ecrã de edição
            Control? screen = null;
            TableEditorView? editor = null;
            Navigate(item.Name, () =>
            {
                if (screen == null)
                    screen = BuildTableEditor(item, table, out editor);
                editor!.Reload();
                return screen;
            });
        }

        private Control BuildTableEditor(AssetItem item, TableModel table, out TableEditorView editorView)
        {
            AssetSession current = session!;
            TableEditorView editor = new TableEditorView(table);
            editorView = editor;
            editor.EditRequested += row => Navigate("Editar linha", () => BuildRowEditor(table, row));
            TextBlock note = Ui.Text(table.Description, 12, false, Ui.Muted);
            note.Margin = new Thickness(12, 8, 12, 0);

            Button save = ActionButton("Guardar na tabela", async () =>
            {
                await Task.Run(() => current.SaveTable(item, table));
                Status("Tabela guardada no ficheiro aberto. Falta guardar o bundle (ecrã anterior, \"Guardar bundle como…\").");
            }, true);
            Border footer = new Border { Padding = new Thickness(12, 4, 12, 8), Child = save };

            DockPanel root = new DockPanel();
            DockPanel.SetDock(note, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(note);
            root.Children.Add(footer);
            root.Children.Add(editor);
            return root;
        }

        private Control BuildHexScreen(AssetItem item, byte[] data, out HexEditorView hexView)
        {
            AssetSession current = session!;
            HexEditorView hex = new HexEditorView(data);
            hexView = hex;
            hex.EditRequested += offset => Navigate("Editar bytes", () => BuildHexRowEditor(hex, offset));

            Button replace = Ui.Button("Substituir texto");
            replace.Click += (_, _) => Navigate("Substituir texto", () => BuildReplaceText(hex));
            Button save = ActionButton("Guardar", async () =>
            {
                await Task.Run(() => current.SaveBytes(item, hex.Data));
                Status("Guardado no ficheiro aberto. Falta guardar o bundle (ecrã anterior).");
            }, true);
            Border footer = new Border { Padding = new Thickness(12, 4, 12, 8), Child = Ui.Row(replace, save) };

            DockPanel root = new DockPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            root.Children.Add(hex);
            return root;
        }

        private Control BuildHexRowEditor(HexEditorView hex, int offset)
        {
            TextBox box = new TextBox { Text = hex.RowHex(offset), MinHeight = 48, FontFamily = new Avalonia.Media.FontFamily("monospace") };
            return Ui.Page(
                Ui.Card(Ui.Text($"Posição {offset:X6}. Muda os valores em hexadecimal; o número de bytes tem de ficar igual.", 14)),
                Ui.Text("BYTES (HEX)", 11, true, Ui.Muted), box,
                ActionButton("Aplicar", () =>
                {
                    hex.SetRow(offset, box.Text ?? "");
                    history.Pop();
                    Refresh();
                    Status("Bytes alterados. Falta carregar em \"Guardar\".");
                    return Task.CompletedTask;
                }, true));
        }

        private Control BuildReplaceText(HexEditorView hex)
        {
            TextBox find = new TextBox { Watermark = "Texto atual (ex. Mbape)", MinHeight = 48 };
            TextBox replace = new TextBox { Watermark = "Texto novo, com o mesmo tamanho", MinHeight = 48 };
            return Ui.Page(
                Ui.Card(Ui.Text("Troca todas as ocorrências do texto, em UTF-8 e em UTF-16 (os nomes do jogo costumam ser UTF-16). " +
                                "O texto novo tem de ter o mesmo número de letras.", 14)),
                find, replace,
                ActionButton("Substituir tudo", () =>
                {
                    Status(hex.ReplaceText(find.Text ?? "", replace.Text ?? ""));
                    return Task.CompletedTask;
                }, true));
        }

        // Um campo por coluna; "Aplicar" escreve os valores na linha.
        private Control BuildRowEditor(TableModel table, string[] row)
        {
            List<Control> controls = new List<Control>();
            List<TextBox> boxes = new List<TextBox>();
            for (int c = 0; c < table.Columns.Count; c++)
            {
                controls.Add(Ui.Text(table.Columns[c].ToUpperInvariant(), 11, true, Ui.Muted));
                TextBox box = new TextBox { Text = row[c], MinHeight = 48 };
                boxes.Add(box);
                controls.Add(box);
            }
            Button apply = Ui.Button("Aplicar", true);
            apply.Click += (_, _) =>
            {
                for (int c = 0; c < boxes.Count; c++)
                    row[c] = boxes[c].Text ?? "";
                history.Pop();
                Refresh();
                Status("Linha alterada. Falta carregar em \"Guardar na tabela\".");
            };
            controls.Add(apply);
            return Ui.Page(controls.ToArray());
        }

        // ---------- onde é usado ----------

        private Control BuildReferences(AssetItem item)
        {
            AssetSession current = session!;
            ContentControl holder = new ContentControl
            {
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                Content = Ui.Page(Ui.Text("A procurar…", 14, false, Ui.Muted))
            };

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    int skipped = 0;
                    List<AssetItem> found = await Task.Run(() => current.FindReferences(item, out skipped));
                    if (session != current)
                        return;
                    string note = skipped > 0 ? $" {skipped} assets muito grandes ficaram de fora." : "";
                    if (found.Count == 0)
                    {
                        holder.Content = Ui.Page(Ui.Card(Ui.Text(
                            "Nenhum asset deste ficheiro aponta para " + item.Name +
                            ". Pode ser usado por nome (tabelas do jogo) ou por outro ficheiro." + note, 14)));
                        return;
                    }
                    Status($"{found.Count} assets usam {item.Name}." + note);
                    holder.Content = new GroupedTable<AssetItem>(
                        found,
                        i => new TableRow(i.TypeName, i.Name + (i.IsModified ? " •" : ""),
                                          $"{i.File.Name} · ID {i.Container.PathId}", i.Container.Size),
                        i => Navigate(i.Name, () => BuildAsset(i)),
                        chosen => ShowExport(AssetFormats(current, chosen)),
                        () => current.Revision);
                }
                catch (Exception ex)
                {
                    holder.Content = Ui.Page(Ui.Text("Erro: " + ex.Message));
                }
            }, DispatcherPriority.Background);
            return holder;
        }

        // ---------- importar modelo ----------

        private Task ImportMesh(AssetItem item)
        {
            AssetSession current = session!;
            return PickFile("Escolher modelo (.obj ou .glb)", async (path, name) =>
            {
                MeshModel model = await Task.Run(() => MeshLoader.Load(path, name));
                MeshModel? original = null;
                try
                {
                    original = await Task.Run(() => current.ReadMesh(item));
                }
                catch
                {
                    // o original pode não ser legível; a importação decide
                }
                Navigate("Importar modelo", () => BuildMeshImport(item, model, original));
            });
        }

        private Control BuildMeshImport(AssetItem item, MeshModel model, MeshModel? originalModel)
        {
            AssetSession current = session!;
            int originalParts = originalModel?.SubMeshes.Count ?? 0;
            List<string> lines = new List<string>
            {
                $"Modelo novo: {model.VertexCount} vértices · {model.TriangleCount} triângulos · {model.SubMeshes.Count} partes",
                model.Uvs == null ? "⚠ Sem UV: a textura não vai aparecer bem." : "UV encontradas.",
                "Substitui só a geometria de " + item.Name + ". Materiais e texturas ficam como estão."
            };
            if (originalParts > 0 && originalParts != model.SubMeshes.Count)
                lines.Add($"⚠ O original tem {originalParts} partes (materiais) e o modelo tem {model.SubMeshes.Count}. " +
                          "Cada parte usa o material com o mesmo número.");
            lines.Add("Só funciona em modelos rígidos, sem ossos (como as cabeças).");
            if (originalModel != null && originalModel.VertexCount > 0 && model.VertexCount > 0)
            {
                float[] a = model.GetBounds(), o = originalModel.GetBounds();
                string Size(float[] b) => string.Format(CultureInfo.InvariantCulture, "{0:0.###} × {1:0.###} × {2:0.###}",
                    b[3] - b[0], b[4] - b[1], b[5] - b[2]);
                lines.Add("Tamanho do original: " + Size(o));
                lines.Add("Tamanho do modelo novo: " + Size(a));
            }

            Control fit = originalModel == null
                ? Ui.Text("Não consegui ler o original para ajustar o tamanho.", 13, false, Ui.Muted)
                : ActionButton("Ajustar ao tamanho do original", () =>
                {
                    float factor = model.FitTo(originalModel);
                    history.Pop();
                    Navigate("Importar modelo", () => BuildMeshImport(item, model, originalModel));
                    Status(string.Format(CultureInfo.InvariantCulture, "Modelo ajustado (escala ×{0:0.###}).", factor));
                    return Task.CompletedTask;
                });

            return new MeshView(model, Ui.Text(string.Join("\n", lines), 13, false, Ui.Muted),
                fit,
                ActionButton("Substituir o modelo", async () =>
                {
                    Status("A converter…");
                    await Task.Run(() => current.ReplaceMesh(item, model));
                    history.Pop();
                    Refresh();
                    Status("Modelo substituído. Falta guardar o ficheiro.");
                }, true));
        }

        // ---------- DLL do jogo ----------

        private Task LoadAssembly()
        {
            return PickFile("Escolher a DLL do jogo (Assembly-CSharp.dll)", async (path, name) =>
            {
                GameAssembly loaded = await Task.Run(() => GameAssembly.Load(path));
                gameAssembly = loaded;
                Status($"{loaded.Name}: {loaded.Classes.Count} classes carregadas.");
                Navigate("Classes do jogo", () => BuildClasses(loaded));
            });
        }

        private Control BuildClasses(GameAssembly assembly)
        {
            TextBox input = new TextBox { Watermark = "Nome de classe, campo ou método", MinHeight = 48, Text = "Appearance" };
            return Ui.Page(
                Ui.Card(Ui.Text($"{assembly.Name}: {assembly.Classes.Count} classes. As DLL só têm nomes, sem código. " +
                                "Servem para descobrir como o jogo chama as coisas (por exemplo StarPlayerAppearance).", 14)),
                input,
                ActionButton("Procurar", async () =>
                {
                    string text = input.Text?.Trim() ?? "";
                    if (text.Length < 3)
                        throw new InvalidOperationException("Escreve pelo menos 3 letras.");
                    List<GameClass> found = await Task.Run(() => assembly.Search(text));
                    if (found.Count == 0)
                    {
                        Status($"Nada com \"{text}\".");
                        return;
                    }
                    Status($"{found.Count} classes.");
                    Control? table = null;
                    Navigate($"\"{text}\"", () => table ??= new GroupedTable<GameClass>(
                        found,
                        c => new TableRow(c.Namespace.Length > 0 ? c.Namespace : "Sem namespace", c.Name,
                                          $"{c.Fields.Count} campos · {c.Methods.Count} métodos", 0),
                        c => Navigate(c.Name, () => BuildClass(c)),
                        _ => { },
                        () => 0));
                }, true));
        }

        private Control BuildClass(GameClass c)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine($"{c.FullName}" + (c.BaseType != null ? " : " + c.BaseType : ""));
            text.AppendLine();
            text.AppendLine("CAMPOS");
            foreach (GameField f in c.Fields)
                text.AppendLine($"  {(f.IsStatic ? "static " : "")}{f.Type} {f.Name}");
            text.AppendLine();
            text.AppendLine("MÉTODOS");
            foreach (string m in c.Methods)
                text.AppendLine("  " + m);
            return Ui.Page(Ui.Card(new SelectableTextBlock
            {
                Text = text.ToString(), TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = Ui.Foreground, FontSize = 13
            }));
        }
    }
}
