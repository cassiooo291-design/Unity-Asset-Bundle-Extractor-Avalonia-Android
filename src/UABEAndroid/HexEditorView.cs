using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace UABEAndroid
{
    // Editor binário em páginas: ver os bytes, procurar texto, ir para um ponto e alterar bytes (sem mudar o tamanho).
    public class HexEditorView : UserControl
    {
        public const int RowBytes = 8;
        private const int PageRows = 40;

        private readonly StackPanel rowsPanel = new StackPanel();
        private readonly ScrollViewer scroller;
        private readonly TextBlock info = Ui.Text("", 12, false, Ui.Muted);
        private readonly TextBox search = new TextBox { Watermark = "Texto a procurar", MinHeight = 44 };
        private readonly TextBox jump = new TextBox { Watermark = "Ir para (hex, ex. 1A40)", MinHeight = 44 };
        private int page;
        private int highlight = -1;
        private int lastFound = -1;

        public byte[] Data { get; }
        public bool IsEdited { get; set; }
        public event Action<int>? EditRequested;

        public HexEditorView(byte[] data)
        {
            Data = data;

            Button find = Ui.Button("Procurar");
            find.Click += (_, _) => FindNext();
            Button go = Ui.Button("Ir");
            go.Click += (_, _) => Jump();
            Button previous = Ui.Button("◀");
            previous.Click += (_, _) => GoToPage(page - 1);
            Button next = Ui.Button("▶");
            next.Click += (_, _) => GoToPage(page + 1);

            Grid searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,110"), Margin = new Thickness(12, 8, 12, 0) };
            Grid.SetColumn(find, 1);
            searchRow.Children.Add(search);
            searchRow.Children.Add(find);
            Grid jumpRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,110"), Margin = new Thickness(12, 4, 12, 0) };
            Grid.SetColumn(go, 1);
            jumpRow.Children.Add(jump);
            jumpRow.Children.Add(go);
            StackPanel top = new StackPanel();
            top.Children.Add(searchRow);
            top.Children.Add(jumpRow);

            Grid pager = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*,80"), Margin = new Thickness(12, 4) };
            Grid.SetColumn(info, 1);
            Grid.SetColumn(next, 2);
            info.HorizontalAlignment = HorizontalAlignment.Center;
            info.VerticalAlignment = VerticalAlignment.Center;
            info.TextAlignment = TextAlignment.Center;
            pager.Children.Add(previous);
            pager.Children.Add(info);
            pager.Children.Add(next);

            scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = rowsPanel
            };

            DockPanel root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(pager, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(pager);
            root.Children.Add(scroller);
            Content = root;

            GoToPage(0);
        }

        private int PageBytes => PageRows * RowBytes;
        private int Pages => Math.Max(1, (Data.Length + PageBytes - 1) / PageBytes);

        public void Reload() => GoToPage(page);

        public void GoToPage(int number)
        {
            page = Math.Clamp(number, 0, Pages - 1);
            rowsPanel.Children.Clear();
            int start = page * PageBytes;
            for (int offset = start; offset < Math.Min(Data.Length, start + PageBytes); offset += RowBytes)
                rowsPanel.Children.Add(BuildRow(offset));
            info.Text = $"Página {page + 1} de {Pages}\n{Data.Length} bytes";
            scroller.Offset = new Vector(0, 0);
        }

        private Control BuildRow(int offset)
        {
            int count = Math.Min(RowBytes, Data.Length - offset);
            StringBuilder hex = new StringBuilder();
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < RowBytes; i++)
            {
                if (i < count)
                {
                    byte b = Data[offset + i];
                    hex.Append(b.ToString("X2")).Append(' ');
                    text.Append(b >= 32 && b < 127 ? (char)b : '.');
                }
                else
                {
                    hex.Append("   ");
                }
            }

            Button button = new Button
            {
                Content = new TextBlock
                {
                    Text = $"{offset:X6}  {hex} {text}", FontFamily = new FontFamily("monospace"), FontSize = 13,
                    Foreground = Ui.Foreground
                },
                Height = 38, Padding = new Thickness(8, 0), Margin = new Thickness(0, 1),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = offset == highlight ? Ui.Accent : Ui.Raised
            };
            button.Click += (_, _) =>
            {
                highlight = offset;
                EditRequested?.Invoke(offset);
            };
            return button;
        }

        // ---------- procurar e saltar ----------

        // Procura o texto como UTF-8 e como UTF-16 e fica com a ocorrência mais próxima.
        private void FindNext()
        {
            string text = search.Text ?? "";
            if (text.Length < 2)
            {
                info.Text = "Escreve pelo menos 2 letras.";
                return;
            }
            int from = lastFound + 1;
            List<int> ahead = new List<int>(), all = new List<int>();
            foreach (Encoding encoding in new Encoding[] { Encoding.UTF8, Encoding.Unicode })
            {
                byte[] pattern = encoding.GetBytes(text);
                int found = IndexOf(pattern, from);
                if (found >= 0)
                    ahead.Add(found);
                found = IndexOf(pattern, 0);
                if (found >= 0)
                    all.Add(found);
            }
            // a ocorrência seguinte; se não houver, volta ao princípio
            int best = ahead.Count > 0 ? ahead.Min() : all.Count > 0 ? all.Min() : -1;
            if (best < 0)
            {
                info.Text = "Não encontrado.";
                return;
            }
            lastFound = best;
            Show(best);
        }

        private void Jump()
        {
            string text = (jump.Text ?? "").Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            if (!int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out int offset) || offset < 0 || offset >= Data.Length)
            {
                info.Text = $"Escreve um valor hexadecimal entre 0 e {Data.Length - 1:X}.";
                return;
            }
            Show(offset);
        }

        private void Show(int offset)
        {
            highlight = offset / RowBytes * RowBytes;
            GoToPage(offset / PageBytes);
            info.Text = $"Encontrado em {offset:X6}\nPágina {page + 1} de {Pages}";
        }

        private int IndexOf(byte[] pattern, int from)
        {
            if (pattern.Length == 0 || from >= Data.Length)
                return -1;
            int index = ((ReadOnlySpan<byte>)Data).Slice(from).IndexOf(pattern);
            return index < 0 ? -1 : from + index;
        }

        // ---------- alterações ----------

        public string RowHex(int offset)
        {
            int count = Math.Min(RowBytes, Data.Length - offset);
            return string.Join(" ", Data.Skip(offset).Take(count).Select(b => b.ToString("X2")));
        }

        // Escreve os bytes da linha; o tamanho tem de ser o mesmo.
        public void SetRow(int offset, string hex)
        {
            string clean = new string(hex.Where(Uri.IsHexDigit).ToArray());
            int count = Math.Min(RowBytes, Data.Length - offset);
            if (clean.Length != count * 2)
                throw new FormatException($"Esta linha tem {count} bytes ({count * 2} dígitos hexadecimais).");
            for (int i = 0; i < count; i++)
                Data[offset + i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            IsEdited = true;
        }

        // Troca todas as ocorrências de um texto por outro do mesmo tamanho, em UTF-8 e em UTF-16.
        public string ReplaceText(string find, string replace)
        {
            if (find.Length < 2)
                throw new ArgumentException("Escreve pelo menos 2 letras para procurar.");
            StringBuilder result = new StringBuilder();
            int total = 0;
            foreach ((string Name, Encoding enc) in new[] { ("UTF-8", (Encoding)Encoding.UTF8), ("UTF-16", Encoding.Unicode) })
            {
                byte[] from = enc.GetBytes(find), to = enc.GetBytes(replace);
                if (from.Length != to.Length)
                {
                    result.Append($"{Name}: tamanho diferente, ignorado. ");
                    continue;
                }
                int count = 0, at = 0;
                while ((at = IndexOf(from, at)) >= 0)
                {
                    to.CopyTo(Data, at);
                    at += to.Length;
                    count++;
                }
                total += count;
                result.Append($"{Name}: {count} substituições. ");
            }
            if (total > 0)
                IsEdited = true;
            return result.ToString().Trim();
        }
    }
}
