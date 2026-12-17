using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace UABEAndroid
{
    public interface ISelectable
    {
        bool Selecting { get; }
        void StopSelecting();
    }

    public record TableRow(string Group, string Title, string Detail, long Size);

    // Uma tabela por tipo, que se abre e fecha, com seleção múltipla.
    // Tudo vive numa única lista virtualizada para aguentar milhares de linhas.
    public class GroupedTable<T> : UserControl, ISelectable where T : class
    {
        private enum Kind { Header, Item }

        private sealed record Line(Kind Kind, string Group, T? Item, int Index);

        private static readonly string[] FirstGroups = { "Assets", "Texture2D", "Sprite", "AudioClip", "VideoClip", "TextAsset" };

        private readonly IReadOnlyList<T> items;
        private readonly Func<T, TableRow> describe;
        private readonly Func<int> revision;
        private readonly ObservableCollection<Line> lines = new ObservableCollection<Line>();
        private readonly HashSet<string> expanded = new HashSet<string>();
        private readonly HashSet<T> selected = new HashSet<T>();
        private Dictionary<string, List<T>> groups = new Dictionary<string, List<T>>();
        private int shownRevision;

        private readonly TextBox searchBox = new TextBox
        {
            Watermark = "Pesquisar nome, tipo ou ID", MinHeight = 48, CornerRadius = new CornerRadius(12),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        private readonly Button selectButton = Ui.Button("Selecionar");
        private readonly TextBlock selectedText = Ui.Text("", 14, true);
        private readonly Border selectionBar;
        private readonly Control? footer;

        private event Action? SelectionChanged;

        public bool Selecting { get; private set; }

        public GroupedTable(IReadOnlyList<T> items, Func<T, TableRow> describe, Action<T> open,
                            Action<IReadOnlyList<T>> export, Func<int> revision, Control? footer = null)
        {
            this.items = items;
            this.describe = describe;
            this.revision = revision;
            this.footer = footer;
            shownRevision = revision();

            ListBox list = new ListBox { ItemsSource = lines, Background = Brushes.Transparent };
            list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
                    new Setter(Layoutable.MinHeightProperty, 0.0)
                }
            });
            list.ItemTemplate = new FuncDataTemplate<Line>((line, _) =>
            {
                if (line == null)
                    return new Panel();
                return line.Kind == Kind.Header ? BuildHeader(line.Group) : BuildItem(line, open);
            });

            Grid top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 10) };
            selectButton.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(selectButton, 1);
            top.Children.Add(searchBox);
            top.Children.Add(selectButton);

            Button all = Ui.Button("Todos");
            Button exportButton = Ui.Button("Exportar", true);
            all.Click += (_, _) =>
            {
                // "Todos" respeita a pesquisa atual
                List<T> visible = groups.Values.SelectMany(g => g).ToList();
                if (visible.All(selected.Contains))
                    selected.ExceptWith(visible);
                else
                    selected.UnionWith(visible);
                NotifySelection();
            };
            exportButton.Click += (_, _) =>
            {
                if (selected.Count > 0)
                    export(items.Where(selected.Contains).ToList());
            };

            Grid bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            selectedText.VerticalAlignment = VerticalAlignment.Center;
            all.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(all, 1);
            Grid.SetColumn(exportButton, 2);
            bar.Children.Add(selectedText);
            bar.Children.Add(all);
            bar.Children.Add(exportButton);
            selectionBar = new Border { Background = Ui.Surface, Padding = new Thickness(12), Child = bar, IsVisible = false };

            DockPanel panel = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);
            DockPanel.SetDock(selectionBar, Dock.Bottom);
            panel.Children.Add(selectionBar);
            if (footer != null)
            {
                DockPanel.SetDock(footer, Dock.Bottom);
                panel.Children.Add(footer);
            }
            panel.Children.Add(list);
            Content = panel;

            selectButton.Click += (_, _) =>
            {
                if (Selecting)
                    StopSelecting();
                else
                    StartSelecting();
            };
            searchBox.TextChanged += (_, _) => Rebuild();

            Rebuild();
            if (groups.Count == 1)
                Toggle(groups.Keys.First());
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (shownRevision != revision())
            {
                shownRevision = revision();
                Rebuild();
            }
        }

        private void StartSelecting()
        {
            Selecting = true;
            selectButton.Content = "Cancelar";
            selectionBar.IsVisible = true;
            if (footer != null)
                footer.IsVisible = false;
            NotifySelection();
        }

        public void StopSelecting()
        {
            Selecting = false;
            selected.Clear();
            selectButton.Content = "Selecionar";
            selectionBar.IsVisible = false;
            if (footer != null)
                footer.IsVisible = true;
            NotifySelection();
        }

        private void NotifySelection()
        {
            selectedText.Text = $"{selected.Count} selecionados";
            SelectionChanged?.Invoke();
        }

        private void Rebuild()
        {
            string search = searchBox.Text?.Trim() ?? "";
            groups = items
                .Select(item => (item, row: describe(item)))
                .Where(x => search.Length == 0 ||
                            x.row.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            x.row.Detail.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            x.row.Group.Contains(search, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.row.Group, x => x.item)
                .OrderBy(g => Array.IndexOf(FirstGroups, g.Key) is int i && i >= 0 ? i : FirstGroups.Length)
                .ThenBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.ToList());

            lines.Clear();
            foreach (var group in groups)
            {
                lines.Add(new Line(Kind.Header, group.Key, null, 0));
                if (search.Length > 0 || expanded.Contains(group.Key))
                {
                    int index = 0;
                    foreach (T item in group.Value)
                        lines.Add(new Line(Kind.Item, group.Key, item, index++));
                }
            }
        }

        private void Toggle(string group)
        {
            int header = 0;
            while (header < lines.Count && !(lines[header].Kind == Kind.Header && lines[header].Group == group))
                header++;
            if (header == lines.Count)
                return;

            bool open = header + 1 < lines.Count && lines[header + 1].Kind == Kind.Item;
            if (open)
            {
                expanded.Remove(group);
                while (header + 1 < lines.Count && lines[header + 1].Kind == Kind.Item)
                    lines.RemoveAt(header + 1);
            }
            else
            {
                expanded.Add(group);
                int index = 0;
                foreach (T item in groups[group])
                {
                    lines.Insert(header + 1 + index, new Line(Kind.Item, group, item, index));
                    index++;
                }
            }
            // atualiza a seta do cabeçalho
            lines[header] = new Line(Kind.Header, group, null, open ? 0 : 1);
        }

        // Atualiza uma linha visível quando a seleção muda.
        private void Watch(Control control, Action update)
        {
            control.AttachedToVisualTree += (_, _) =>
            {
                SelectionChanged -= update;
                SelectionChanged += update;
                update();
            };
            control.DetachedFromVisualTree += (_, _) => SelectionChanged -= update;
            update();
        }

        private static CheckBox Check() => new CheckBox
        {
            IsHitTestVisible = false, MinWidth = 36, VerticalAlignment = VerticalAlignment.Center
        };

        private Control BuildHeader(string group)
        {
            List<T> members = groups.TryGetValue(group, out List<T>? found) ? found : new List<T>();
            bool open = expanded.Contains(group) || !string.IsNullOrWhiteSpace(searchBox.Text);

            Grid grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };

            CheckBox check = Check();
            Border checkArea = new Border { Background = Brushes.Transparent, MinHeight = 48, Child = check };
            checkArea.Tapped += (_, e) =>
            {
                e.Handled = true;
                if (members.All(selected.Contains))
                    selected.ExceptWith(members);
                else
                    selected.UnionWith(members);
                NotifySelection();
            };

            Border badge = Ui.Badge(group);
            badge.Margin = new Thickness(0, 0, 10, 0);

            StackPanel names = Ui.Column(2);
            names.VerticalAlignment = VerticalAlignment.Center;
            TextBlock title = Ui.OneLine(group, 16);
            title.FontWeight = FontWeight.SemiBold;
            names.Children.Add(title);
            names.Children.Add(Ui.OneLine(
                $"{members.Count} {(members.Count == 1 ? "item" : "itens")} · {Ui.FormatSize(members.Sum(m => describe(m).Size))}",
                12, Ui.Muted));

            TextBlock arrow = Ui.Text(open ? "▲" : "▼", 12, false, Ui.Muted);
            arrow.VerticalAlignment = VerticalAlignment.Center;

            Grid.SetColumn(badge, 1);
            Grid.SetColumn(names, 2);
            Grid.SetColumn(arrow, 3);
            grid.Children.Add(checkArea);
            grid.Children.Add(badge);
            grid.Children.Add(names);
            grid.Children.Add(arrow);

            StackPanel content = Ui.Column(8);
            content.Children.Add(grid);
            if (open)
            {
                Grid columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                columns.Children.Add(Ui.Text("NOME", 11, true, Ui.Muted));
                TextBlock size = Ui.Text("TAMANHO", 11, true, Ui.Muted);
                Grid.SetColumn(size, 1);
                columns.Children.Add(size);
                content.Children.Add(columns);
            }

            Border card = new Border
            {
                Background = Ui.Raised, Padding = new Thickness(12, 10), Child = content,
                Margin = new Thickness(12, 10, 12, 0),
                CornerRadius = open ? new CornerRadius(14, 14, 0, 0) : new CornerRadius(14)
            };
            card.Tapped += (_, _) => Toggle(group);

            Watch(card, () =>
            {
                checkArea.IsVisible = Selecting;
                int count = members.Count(selected.Contains);
                check.IsChecked = count == 0 ? false : count == members.Count ? true : (bool?)null;
            });
            return card;
        }

        private Control BuildItem(Line line, Action<T> open)
        {
            T item = line.Item!;
            TableRow row = describe(item);
            bool last = line.Index == groups[line.Group].Count - 1;

            Grid grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 44 };
            CheckBox check = Check();

            StackPanel names = Ui.Column(2);
            names.VerticalAlignment = VerticalAlignment.Center;
            names.Children.Add(Ui.OneLine(row.Title, 14));
            names.Children.Add(Ui.OneLine(row.Detail, 11, Ui.Muted));

            TextBlock size = Ui.Text(Ui.FormatSize(row.Size), 12, false, Ui.Muted);
            size.VerticalAlignment = VerticalAlignment.Center;
            size.Margin = new Thickness(10, 0, 0, 0);

            Grid.SetColumn(names, 1);
            Grid.SetColumn(size, 2);
            grid.Children.Add(check);
            grid.Children.Add(names);
            grid.Children.Add(size);

            Border border = new Border
            {
                Padding = new Thickness(12, 6), Margin = new Thickness(12, 0), Child = grid,
                BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = last ? new CornerRadius(0, 0, 14, 14) : new CornerRadius(0)
            };
            border.Tapped += (_, _) =>
            {
                if (!Selecting)
                {
                    open(item);
                    return;
                }
                if (!selected.Remove(item))
                    selected.Add(item);
                NotifySelection();
            };

            Watch(border, () =>
            {
                bool isSelected = selected.Contains(item);
                check.IsVisible = Selecting;
                check.IsChecked = isSelected;
                border.Background = isSelected ? Ui.Raised : line.Index % 2 == 0 ? Ui.Surface : Ui.SurfaceAlt;
            });
            return border;
        }
    }
}
