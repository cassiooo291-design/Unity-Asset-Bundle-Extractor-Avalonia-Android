using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace UABEAndroid
{
    // Grelha de uma tabela: células editáveis, procurar, copiar, acrescentar e apagar linhas.
    public class TableEditorView : UserControl
    {
        private const double NumberWidth = 56;

        private readonly TableModel table;
        private readonly double[] widths;
        private const int PageSize = 40;
        private readonly StackPanel rowsPanel;
        private readonly ScrollViewer scroller;
        private readonly TextBlock pageLabel = Ui.Text("", 13, false, Ui.Muted);
        private int page;
        private List<string[]> view = new List<string[]>();
        private readonly TextBox search;
        private readonly TextBlock info = Ui.Text("", 12, false, Ui.Muted);
        private string[]? selected;
        private Button? selectedButton;

        public bool IsEdited { get; private set; }
        public event Action? Edited;
        public event Action<string[]>? EditRequested;

        public TableEditorView(TableModel table)
        {
            this.table = table;
            widths = table.Columns.Select((name, c) =>
            {
                int longest = Math.Max(name.Length, table.Rows.Take(300).Select(r => r[c].Length).DefaultIfEmpty(0).Max());
                return Math.Clamp(40 + longest * 9.0, 100, 320);
            }).ToArray();
            double total = NumberWidth + widths.Sum() + 8;

            // cabeçalho com os nomes das colunas
            StackPanel header = new StackPanel { Orientation = Orientation.Horizontal, Height = 36, Width = total };
            header.Children.Add(new Border { Width = NumberWidth });
            for (int c = 0; c < widths.Length; c++)
            {
                header.Children.Add(new TextBlock
                {
                    Text = table.Columns[c], Width = widths[c], FontSize = 12, FontWeight = FontWeight.Bold,
                    Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
                });
            }

            rowsPanel = new StackPanel { Width = total };
            StackPanel content = new StackPanel { Width = total };
            content.Children.Add(header);
            content.Children.Add(rowsPanel);
            ScrollViewer scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = content
            };
            this.scroller = scroller;

            Button previous = Ui.Button("◀");
            previous.Click += (_, _) => GoToPage(page - 1);
            Button next = Ui.Button("▶");
            next.Click += (_, _) => GoToPage(page + 1);
            pageLabel.HorizontalAlignment = HorizontalAlignment.Center;
            pageLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid pager = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*,80"), Margin = new Thickness(12, 0) };
            Grid.SetColumn(pageLabel, 1);
            Grid.SetColumn(next, 2);
            pager.Children.Add(previous);
            pager.Children.Add(pageLabel);
            pager.Children.Add(next);

            search = new TextBox { Watermark = "Procurar nesta tabela", MinHeight = 44 };
            search.TextChanged += (_, _) => Rebuild(selected);

            Button copy = Ui.Button("Copiar linha");
            copy.Click += (_, _) => CopySelected();
            Button add = Ui.Button("Nova linha");
            add.Click += (_, _) => AddRow();
            Button delete = Ui.Button("Apagar linha");
            delete.Click += (_, _) => DeleteSelected();

            StackPanel bottom = Ui.Column(6);
            bottom.Margin = new Thickness(12, 8);
            bottom.Children.Add(info);
            bottom.Children.Add(pager);
            bottom.Children.Add(Ui.Row(copy, add, delete));

            DockPanel root = new DockPanel();
            search.Margin = new Thickness(12, 8, 12, 4);
            DockPanel.SetDock(search, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(search);
            root.Children.Add(bottom);
            root.Children.Add(scroller);
            Content = root;

            Rebuild(null);
        }

        private int IndexOf(string[] row) => table.Rows.FindIndex(r => ReferenceEquals(r, row));

        private void UpdateInfo()
        {
            string text = $"{view.Count} de {table.Rows.Count} linhas";
            if (selected != null)
                text += $" · linha {IndexOf(selected) + 1} selecionada";
            info.Text = text;
        }

        // Recalcula as linhas visíveis (pelo texto de pesquisa) e mostra a página da linha indicada.
        private void Rebuild(string[]? focus)
        {
            string text = search.Text?.Trim() ?? "";
            view = text.Length == 0 ? table.Rows.ToList() : table.Find(text).Select(i => table.Rows[i]).ToList();

            int target = page;
            if (focus != null)
            {
                int position = view.FindIndex(r => ReferenceEquals(r, focus));
                if (position >= 0)
                    target = position / PageSize;
            }
            GoToPage(target);
        }

        private void GoToPage(int number)
        {
            int pages = Math.Max(1, (view.Count + PageSize - 1) / PageSize);
            page = Math.Clamp(number, 0, pages - 1);
            selectedButton = null;
            rowsPanel.Children.Clear();
            int firstRow = page * PageSize;
            foreach (string[] row in view.Skip(firstRow).Take(PageSize))
                rowsPanel.Children.Add(BuildRow(row, IndexOf(row) + 1));
            pageLabel.Text = $"Página {page + 1} de {pages}";
            scroller.Offset = new Vector(scroller.Offset.X, 0);
            UpdateInfo();
        }

        private Control BuildRow(string[] row, int number)
        {
            StackPanel panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock
            {
                Text = number.ToString(), Width = NumberWidth, FontSize = 12, Foreground = Ui.Muted,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            for (int c = 0; c < widths.Length; c++)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = row[c].Length > 0 ? row[c] : "·", Width = widths[c], FontSize = 14, Foreground = Ui.Foreground,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                });
            }

            Button button = new Button
            {
                Content = panel, Height = 48, Padding = new Thickness(0), Margin = new Thickness(0, 1),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = ReferenceEquals(row, selected) ? Ui.Accent : Ui.Raised
            };
            if (ReferenceEquals(row, selected))
                selectedButton = button;
            // tocar numa linha escolhe-a e abre o ecrã para a editar
            button.Click += (_, _) =>
            {
                Select(row, button);
                EditRequested?.Invoke(row);
            };
            return button;
        }

        // Volta a desenhar as linhas, por exemplo depois de editar uma.
        public void Reload()
        {
            IsEdited = true;
            Rebuild(selected);
        }

        private void Select(string[]? row, Button? button)
        {
            if (selectedButton != null)
                selectedButton.Background = Ui.Raised;
            selected = row;
            selectedButton = button;
            if (button != null)
                button.Background = Ui.Accent;
            UpdateInfo();
        }

        private void Changed(string[]? focus)
        {
            IsEdited = true;
            Edited?.Invoke();
            Select(focus, null);
            Rebuild(focus);
        }

        public void AddRow()
        {
            string[] row = table.NewRow();
            // uma linha vazia não passaria o filtro de pesquisa
            if ((search.Text ?? "").Length > 0)
                search.Text = "";
            int at = selected != null ? IndexOf(selected) + 1 : table.Rows.Count;
            table.Rows.Insert(at, row);
            Changed(row);
            EditRequested?.Invoke(row);
        }

        public void CopySelected()
        {
            if (selected == null)
            {
                info.Text = "Toca numa linha para a escolher primeiro.";
                return;
            }
            string[] copy = (string[])selected.Clone();
            table.Rows.Insert(IndexOf(selected) + 1, copy);
            Changed(copy);
            EditRequested?.Invoke(copy);
        }

        public void DeleteSelected()
        {
            if (selected == null)
            {
                info.Text = "Toca numa linha para a escolher primeiro.";
                return;
            }
            int index = IndexOf(selected);
            table.Rows.RemoveAt(index);
            Changed(null);
            info.Text = "Linha apagada. " + info.Text;
        }
    }
}
