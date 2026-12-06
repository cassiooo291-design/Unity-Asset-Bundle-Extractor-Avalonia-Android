using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace UABEAndroid
{
    // Grelha de uma tabela: células editáveis, procurar, copiar, acrescentar e apagar linhas.
    public class TableEditorView : UserControl
    {
        private const double NumberWidth = 56;

        private readonly TableModel table;
        private readonly double[] widths;
        private readonly ListBox list;
        private readonly TextBox search;
        private readonly TextBlock info = Ui.Text("", 12, false, Ui.Muted);
        private ObservableCollection<string[]> shown = new ObservableCollection<string[]>();
        private string[]? selected;
        private Button? selectedButton;

        public bool IsEdited { get; private set; }
        public event Action? Edited;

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

            list = new ListBox
            {
                Background = Brushes.Transparent, Width = total,
                ItemTemplate = new FuncDataTemplate<string[]>((row, _) => BuildRow(row))
            };

            Grid grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Width = total };
            Grid.SetRow(list, 1);
            grid.Children.Add(header);
            grid.Children.Add(list);
            ScrollViewer scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = grid
            };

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
            string text = $"{shown.Count} de {table.Rows.Count} linhas";
            if (selected != null)
                text += $" · linha {IndexOf(selected) + 1} selecionada";
            info.Text = text;
        }

        // Recalcula as linhas visíveis (pelo texto de pesquisa) e volta a mostrar a linha indicada.
        private void Rebuild(string[]? focus)
        {
            string text = search.Text?.Trim() ?? "";
            IEnumerable<string[]> rows = text.Length == 0
                ? table.Rows
                : table.Find(text).Select(i => table.Rows[i]);
            shown = new ObservableCollection<string[]>(rows);
            list.ItemsSource = shown;
            UpdateInfo();

            if (focus != null)
            {
                int position = shown.IndexOf(focus);
                if (position >= 0)
                    Dispatcher.UIThread.Post(() => list.ScrollIntoView(position), DispatcherPriority.Background);
            }
        }

        private Control BuildRow(string[] row)
        {
            StackPanel panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 48 };
            Button number = new Button
            {
                Content = (IndexOf(row) + 1).ToString(), Width = NumberWidth, MinHeight = 40, FontSize = 12,
                Padding = new Thickness(2), HorizontalContentAlignment = HorizontalAlignment.Center,
                Foreground = Ui.Foreground, Background = ReferenceEquals(row, selected) ? Ui.Accent : Ui.Raised
            };
            if (ReferenceEquals(row, selected))
                selectedButton = number;
            number.Click += (_, _) => Select(row, number);
            panel.Children.Add(number);

            for (int c = 0; c < widths.Length; c++)
            {
                int column = c;
                TextBox box = new TextBox
                {
                    Text = row[c], Width = widths[c], MinHeight = 40, FontSize = 13, Margin = new Thickness(2, 0, 0, 0)
                };
                box.TextChanged += (_, _) =>
                {
                    string value = box.Text ?? "";
                    if (row[column] != value)
                    {
                        row[column] = value;
                        IsEdited = true;
                        Edited?.Invoke();
                    }
                };
                box.GotFocus += (_, _) =>
                {
                    if (!ReferenceEquals(selected, row))
                        Select(row, number);
                };
                panel.Children.Add(box);
            }
            return panel;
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
        }

        public void CopySelected()
        {
            if (selected == null)
            {
                info.Text = "Toca no número de uma linha (ou numa célula) para a escolher primeiro.";
                return;
            }
            string[] copy = (string[])selected.Clone();
            table.Rows.Insert(IndexOf(selected) + 1, copy);
            Changed(copy);
        }

        public void DeleteSelected()
        {
            if (selected == null)
            {
                info.Text = "Toca no número de uma linha (ou numa célula) para a escolher primeiro.";
                return;
            }
            int index = IndexOf(selected);
            table.Rows.RemoveAt(index);
            Changed(null);
            info.Text = "Linha apagada. " + info.Text;
        }
    }
}
