using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UABEAndroid
{
    public enum TableKind
    {
        // texto com colunas separadas por vírgula, ponto e vírgula ou tabulação
        Delimited,
        // um texto por linha
        Lines,
        // StarPlayerAppearance: ID do jogador + cabeça, cabelo, cabelo 2, cara, nome
        Appearance,
        // GlobalTables: várias listas de nomes (barbas, caras, cabeças...)
        NameLists
    }

    // Uma tabela editável em grelha, lida de um TextAsset. Guardar devolve os bytes do mesmo formato.
    public sealed class TableModel
    {
        public TableKind Kind { get; private set; }
        public List<string> Columns { get; private set; } = new List<string>();
        public List<string[]> Rows { get; private set; } = new List<string[]>();
        public string Description { get; private set; } = "";

        // usados por Delimited
        private char delimiter = ',';
        private bool header = true;
        private bool bom;
        private string newLine = "\n";
        private bool endsWithNewLine;
        private int originalColumns;

        // usados por NameLists
        private int listCount;
        private byte[] tail = Array.Empty<byte>();

        public bool CanChangeColumns => Kind == TableKind.Delimited;

        // devolve null se os dados não forem texto nem um formato conhecido
        public static TableModel? TryLoad(byte[] data)
        {
            return TryAppearance(data) ?? TryNameLists(data) ?? TryText(data);
        }

        // ---------- StarPlayerAppearance ----------

        private static readonly string[] AppearanceColumns = { "ID do jogador", "Cabeça", "Cabelo", "Cabelo 2", "Cara", "Nome" };

        private static TableModel? TryAppearance(byte[] data)
        {
            try
            {
                if (data.Length < 8)
                    return null;
                int count = BitConverter.ToInt32(data, 0);
                if (count <= 0 || count > 100000)
                    return null;

                int position = 4;
                List<string[]> rows = new List<string[]>();
                for (int r = 0; r < count; r++)
                {
                    if (position + 4 > data.Length)
                        return null;
                    string[] row = new string[6];
                    row[0] = BitConverter.ToInt32(data, position).ToString();
                    position += 4;
                    for (int c = 1; c < 6; c++)
                    {
                        string? text = ReadShortString(data, ref position);
                        if (text == null)
                            return null;
                        row[c] = text;
                    }
                    rows.Add(row);
                }
                if (position != data.Length)
                    return null;

                // um formato tão rígido tem de parecer mesmo nomes
                if (rows.Any(r => r[1].Length == 0 || r[1].Any(ch => char.IsControl(ch))))
                    return null;

                return new TableModel
                {
                    Kind = TableKind.Appearance,
                    Columns = AppearanceColumns.ToList(),
                    Rows = rows,
                    Description = "Aparência dos jogadores especiais (cabeça, cabelo, cara)"
                };
            }
            catch
            {
                return null;
            }
        }

        private static string? ReadShortString(byte[] data, ref int position)
        {
            if (position >= data.Length)
                return null;
            int length = data[position];
            if (position + 1 + length > data.Length)
                return null;
            string text = Encoding.UTF8.GetString(data, position + 1, length);
            position += 1 + length;
            return text;
        }

        // ---------- GlobalTables ----------

        private static TableModel? TryNameLists(byte[] data)
        {
            try
            {
                int position = 0;
                List<string[]> rows = new List<string[]>();
                int lists = 0;
                while (position + 4 <= data.Length)
                {
                    int start = position;
                    int count = BitConverter.ToInt32(data, position);
                    if (count < 0 || count > 100000)
                        break;
                    position += 4;
                    List<string[]> part = new List<string[]>();
                    bool ok = true;
                    for (int i = 0; i < count; i++)
                    {
                        string? text = ReadShortString(data, ref position);
                        if (text == null || text.Any(ch => char.IsControl(ch)))
                        {
                            ok = false;
                            break;
                        }
                        part.Add(new[] { (lists + 1).ToString(), text });
                    }
                    if (!ok)
                    {
                        position = start;
                        break;
                    }
                    rows.AddRange(part);
                    lists++;
                }

                // pelo menos duas listas e quase todo o ficheiro explicado; o resto fica guardado tal como está
                if (lists < 2 || rows.Count < 8 || data.Length - position > 1024)
                    return null;

                return new TableModel
                {
                    Kind = TableKind.NameLists,
                    Columns = new List<string> { "Lista", "Nome" },
                    Rows = rows,
                    listCount = lists,
                    tail = data.Skip(position).ToArray(),
                    Description = $"{lists} listas de nomes. A coluna Lista diz a que lista cada nome pertence (1 a {lists})."
                };
            }
            catch
            {
                return null;
            }
        }

        // ---------- texto ----------

        private static TableModel? TryText(byte[] data)
        {
            if (data.Length == 0)
                return null;

            int skip = 0;
            bool bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
            if (bom)
                skip = 3;

            // binário: caracteres de controlo ou UTF-8 inválido
            int controls = 0;
            for (int i = skip; i < data.Length; i++)
                if (data[i] < 9 || (data[i] > 13 && data[i] < 32))
                    controls++;
            if (controls > 0)
                return null;

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(data, skip, data.Length - skip);
            }
            catch
            {
                return null;
            }
            if (text.Length > 20_000_000)
                return null;

            string newLine = text.Contains("\r\n") ? "\r\n" : "\n";
            bool endsWithNewLine = text.EndsWith("\n");
            List<string> lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            if (endsWithNewLine)
                lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0)
                return null;

            char? separator = DetectDelimiter(lines);
            if (separator == null)
            {
                return new TableModel
                {
                    Kind = TableKind.Lines,
                    Columns = new List<string> { "Linha" },
                    Rows = lines.Select(l => new[] { l }).ToList(),
                    bom = bom,
                    newLine = newLine,
                    endsWithNewLine = endsWithNewLine,
                    Description = "Texto simples, uma linha por linha da tabela"
                };
            }

            List<string[]> parsed = ParseDelimited(text, separator.Value);
            if (parsed.Count == 0)
                return null;
            int width = parsed.Max(r => r.Length);
            parsed = parsed.Select(r => r.Length < width ? Pad(r, width) : r).ToList();

            return new TableModel
            {
                Kind = TableKind.Delimited,
                Columns = parsed[0].Select((c, i) => c.Length > 0 ? c : "Coluna " + (i + 1)).ToList(),
                Rows = parsed.Skip(1).ToList(),
                delimiter = separator.Value,
                bom = bom,
                newLine = newLine,
                endsWithNewLine = endsWithNewLine,
                originalColumns = width,
                Description = "Tabela de texto (" + DelimiterName(separator.Value) + "); a primeira linha são os nomes das colunas"
            };
        }

        private static string[] Pad(string[] row, int width)
        {
            string[] result = new string[width];
            for (int i = 0; i < width; i++)
                result[i] = i < row.Length ? row[i] : "";
            return result;
        }

        private static string DelimiterName(char c) => c switch { ',' => "vírgulas", ';' => "ponto e vírgula", _ => "tabulações" };

        private static char? DetectDelimiter(List<string> lines)
        {
            char? best = null;
            int bestScore = 0;
            foreach (char candidate in new[] { '\t', ';', ',' })
            {
                List<int> counts = lines.Take(50).Where(l => l.Length > 0).Select(l => CountOutsideQuotes(l, candidate)).ToList();
                if (counts.Count == 0 || counts[0] == 0)
                    continue;
                int same = counts.Count(n => n == counts[0]);
                // a maior parte das linhas tem o mesmo número de separadores
                if (same * 10 >= counts.Count * 8 && counts[0] * same > bestScore)
                {
                    best = candidate;
                    bestScore = counts[0] * same;
                }
            }
            return best;
        }

        private static int CountOutsideQuotes(string line, char delimiter)
        {
            int count = 0;
            bool quoted = false;
            foreach (char ch in line)
            {
                if (ch == '"')
                    quoted = !quoted;
                else if (ch == delimiter && !quoted)
                    count++;
            }
            return count;
        }

        // Lê campos com aspas (""), incluindo quebras de linha dentro das aspas.
        public static List<string[]> ParseDelimited(string text, char delimiter)
        {
            List<string[]> rows = new List<string[]>();
            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool quoted = false, any = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            quoted = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                    continue;
                }

                if (c == '"' && field.Length == 0)
                {
                    quoted = true;
                    any = true;
                }
                else if (c == delimiter)
                {
                    row.Add(field.ToString());
                    field.Clear();
                    any = true;
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    if (any || field.Length > 0)
                    {
                        row.Add(field.ToString());
                        rows.Add(row.ToArray());
                    }
                    row.Clear();
                    field.Clear();
                    any = false;
                }
                else
                {
                    field.Append(c);
                    any = true;
                }
            }
            if (any || field.Length > 0)
            {
                row.Add(field.ToString());
                rows.Add(row.ToArray());
            }
            return rows;
        }

        private string Quote(string value)
        {
            if (value.IndexOfAny(new[] { delimiter, '"', '\n', '\r' }) >= 0)
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        // ---------- edição ----------

        public string[] NewRow()
        {
            string[] row = new string[Columns.Count];
            for (int i = 0; i < row.Length; i++)
                row[i] = "";
            if (Kind == TableKind.Appearance)
                row[0] = "0";
            if (Kind == TableKind.NameLists)
                row[0] = "1";
            return row;
        }

        public string[] CopyRow(int index) => (string[])Rows[index].Clone();

        // Verifica os valores antes de guardar; devolve o motivo do erro ou null.
        public string? Validate()
        {
            for (int r = 0; r < Rows.Count; r++)
            {
                string[] row = Rows[r];
                if (Kind == TableKind.Appearance)
                {
                    if (!int.TryParse(row[0], out _))
                        return $"Linha {r + 1}: o ID do jogador tem de ser um número inteiro.";
                    for (int c = 1; c < 6; c++)
                        if (Encoding.UTF8.GetByteCount(row[c]) > 255)
                            return $"Linha {r + 1}: o texto da coluna \"{Columns[c]}\" é demasiado longo (máximo 255 bytes).";
                }
                else if (Kind == TableKind.NameLists)
                {
                    if (!int.TryParse(row[0], out int list) || list < 1 || list > listCount)
                        return $"Linha {r + 1}: a lista tem de ser um número de 1 a {listCount}.";
                    if (Encoding.UTF8.GetByteCount(row[1]) > 255)
                        return $"Linha {r + 1}: o nome é demasiado longo (máximo 255 bytes).";
                }
            }
            return null;
        }

        public byte[] Save()
        {
            string? error = Validate();
            if (error != null)
                throw new InvalidOperationException(error);

            switch (Kind)
            {
                case TableKind.Appearance:
                {
                    using System.IO.MemoryStream stream = new System.IO.MemoryStream();
                    using System.IO.BinaryWriter writer = new System.IO.BinaryWriter(stream);
                    writer.Write(Rows.Count);
                    foreach (string[] row in Rows)
                    {
                        writer.Write(int.Parse(row[0]));
                        for (int c = 1; c < 6; c++)
                            WriteShortString(writer, row[c]);
                    }
                    writer.Flush();
                    return stream.ToArray();
                }
                case TableKind.NameLists:
                {
                    using System.IO.MemoryStream stream = new System.IO.MemoryStream();
                    using System.IO.BinaryWriter writer = new System.IO.BinaryWriter(stream);
                    for (int list = 1; list <= listCount; list++)
                    {
                        List<string[]> part = Rows.Where(r => int.Parse(r[0]) == list).ToList();
                        writer.Write(part.Count);
                        foreach (string[] row in part)
                            WriteShortString(writer, row[1]);
                    }
                    writer.Write(tail);
                    writer.Flush();
                    return stream.ToArray();
                }
                default:
                    return SaveText();
            }
        }

        private static void WriteShortString(System.IO.BinaryWriter writer, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            writer.Write((byte)bytes.Length);
            writer.Write(bytes);
        }

        private byte[] SaveText()
        {
            StringBuilder text = new StringBuilder();
            if (Kind == TableKind.Lines)
            {
                text.Append(string.Join(newLine, Rows.Select(r => r[0])));
            }
            else
            {
                text.Append(string.Join(delimiter, Columns.Select(Quote)));
                foreach (string[] row in Rows)
                {
                    text.Append(newLine);
                    text.Append(string.Join(delimiter, row.Select(Quote)));
                }
            }
            if (endsWithNewLine)
                text.Append(newLine);

            byte[] body = new UTF8Encoding(false).GetBytes(text.ToString());
            return bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
        }

        // ---------- pesquisa ----------

        public List<int> Find(string text)
        {
            List<int> found = new List<int>();
            if (text.Length == 0)
                return found;
            for (int r = 0; r < Rows.Count; r++)
                if (Rows[r].Any(v => v.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    found.Add(r);
            return found;
        }
    }
}
