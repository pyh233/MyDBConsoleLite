using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MyDBConsoleLite;

internal static class Transfer
{
    internal static string Identifier(DbKind kind, string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('\0')) throw new ArgumentException("无效的数据库对象名称。");
        if (kind == DbKind.SqlServer) return "[" + name.Replace("]", "]]") + "]";
        string quote = kind == DbKind.MySql ? "`" : "\"";
        return quote + name.Replace(quote, quote + quote) + quote;
    }

    internal static string Literal(DbKind kind, string text, SqliteStorage storage = SqliteStorage.Text)
    {
        if (kind == DbKind.SQLite && storage is SqliteStorage.Integer or SqliteStorage.Real)
        {
            object number = DbSession.SqliteValue(storage, text);
            if (number is long integer) return integer.ToString(CultureInfo.InvariantCulture);
            double value = (double)number;
            if (double.IsInfinity(value)) return value < 0 ? "-1e999" : "1e999";
            string literal = value.ToString("R", CultureInfo.InvariantCulture);
            return literal.IndexOfAny(['.', 'E']) < 0 ? literal + ".0" : literal;
        }
        if (kind == DbKind.MySql && (text.Contains('\\') || text.Contains('\0')))
            // A string literal follows the destination column's collation, unlike CONVERT.
            return $"_utf8mb4 X'{Convert.ToHexString(Encoding.UTF8.GetBytes(text))}'";
        if (kind == DbKind.SQLite && text.Contains('\0'))
            return $"CAST(X'{Convert.ToHexString(Encoding.UTF8.GetBytes(text))}' AS TEXT)";
        if (kind == DbKind.PostgreSql && text.Contains('\\'))
            return "E'" + text.Replace("\\", "\\\\").Replace("'", "''") + "'";
        return (kind == DbKind.SqlServer ? "N'" : "'") + text.Replace("'", "''") + "'";
    }

    private static void Check(DataTable data)
    {
        if (data.ExtendedProperties["Omitted"] is true)
            throw new InvalidOperationException("当前结果中有省略的字段，请减少每页行数或选择较小的列后再导出。");
        if (data.Columns.Count == 0) throw new InvalidOperationException("没有可导出的字段。");
    }

    public static void WriteJson(Stream output, DataTable data, CancellationToken ct = default)
    {
        Check(data);
        using var json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        json.WriteStartArray();
        foreach (DataRowView row in data.DefaultView)
        {
            ct.ThrowIfCancellationRequested();
            json.WriteStartObject();
            foreach (DataColumn column in data.Columns)
            {
                json.WriteString(column.ColumnName, row.Row[column] as string);
                if (json.BytesPending >= 128 * 1024) json.Flush();
            }
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    public static void WriteSql(Stream output, DataTable data, DbKind kind, DbObject? table, DataTable? fields = null, CancellationToken ct = default)
    {
        Check(data);
        if (kind == DbKind.SqlServer)
            throw new NotSupportedException("SQL Server 仅支持导出 CSV 或 JSON。");
        string Id(string name) => Identifier(kind, name);
        string target = table == null ? Id("exported_data") : Id(table.Schema) + "." + Id(table.Name);
        var generated = fields == null ? [] : DesignField.From(fields).Where(f => f.Generated).Select(f => f.Name).ToHashSet();
        var columns = data.Columns.Cast<DataColumn>().Where(c => !generated.Contains(c.ColumnName)).ToArray();
        if (columns.Length == 0) throw new InvalidOperationException("没有可写入的字段。");
        string header = $"INSERT INTO {target} ({string.Join(", ", columns.Select(c => Id(c.ColumnName)))}) VALUES (";
        using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        if (table == null) writer.WriteLine("-- 请将 exported_data 替换为目标表名。");
        foreach (DataRowView row in data.DefaultView)
        {
            ct.ThrowIfCancellationRequested();
            int? sourceIndex = null;
            string Field(DataColumn column)
            {
                if (row.Row[column] is not string text) return "NULL";
                // The exported DataView may be sorted or filtered.
                var storage = kind == DbKind.SQLite
                    ? DbSession.StorageAt(column, sourceIndex ??= data.Rows.IndexOf(row.Row)) : SqliteStorage.Text;
                if (kind == DbKind.SQLite ? storage == SqliteStorage.Blob : column.ExtendedProperties["Binary"] is true)
                {
                    if (!text.StartsWith("0x") || text.Length % 2 != 0 || text.AsSpan(2).ContainsAnyExcept("0123456789abcdefABCDEF"))
                        throw new InvalidOperationException("此列包含混合的二进制和文本值，无法安全导出 SQL。");
                    return "X'" + text[2..] + "'";
                }
                return Literal(kind, text, storage);
            }
            writer.Write(header);
            writer.Write(string.Join(", ", columns.Select(Field)));
            writer.WriteLine(");");
        }
    }

    private static bool FormulaRisk(string text)
    {
        foreach (char c in text)
        {
            if (c is '\t' or '\r' or '\n') return true;
            if (char.IsWhiteSpace(c) || char.IsControl(c)) continue;
            if (c is '+' or '-' && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value)) return false;
            return "=+-@＝＋－＠".Contains(c);
        }
        return false;
    }

    public static void WriteCsv(Stream output, DataTable data, bool spreadsheet = false, CancellationToken ct = default)
    {
        Check(data);
        using var writer = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" };
        string Csv(object? value)
        {
            if (value is null or DBNull) return @"\N";
            string text = value.ToString()!;
            if (spreadsheet && FormulaRisk(text)) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        writer.WriteLine(string.Join(",", data.Columns.Cast<DataColumn>().Select(c => Csv(c.ColumnName))));
        foreach (DataRowView row in data.DefaultView)
        {
            ct.ThrowIfCancellationRequested();
            writer.WriteLine(string.Join(",", row.Row.ItemArray.Select(Csv)));
        }
    }

    // Match macOS: only an unquoted \N is SQL NULL. Empty fields remain empty strings.
    // Preserve line breaks inside quoted fields and reject malformed input before any write.
    internal static async Task<List<string?[]>> ReadCsvAsync(Stream input, CancellationToken ct)
    {
        const int max = 8 * 1024 * 1024;
        using var bytes = new MemoryStream();
        var buffer = new byte[32768];
        int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (bytes.Length + n > max) throw new InvalidDataException("一次最多导入 8 MB 的 UTF-8 CSV。");
            bytes.Write(buffer, 0, n);
        }
        string text = new UTF8Encoding(false, true).GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
        int i = text.StartsWith('\ufeff') ? 1 : 0;
        var rows = new List<string?[]>();
        int cells = 0;
        while (i < text.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (text[i] is '\r' or '\n') { i++; continue; }
            var fields = new List<string?>();
            while (true)
            {
                if (++cells > 500_000 || rows.Count > 10_000)
                    throw new InvalidDataException("一次最多导入 10,000 行和 500,000 个单元格。");
                InvalidDataException Malformed() => new($"CSV 第 {rows.Count + 1} 条记录格式不正确，请检查双引号。");
                if (i < text.Length && text[i] == '"')
                {
                    var value = new StringBuilder();
                    i++;
                    while (true)
                    {
                        int end = text.IndexOf('"', i);
                        if (end < 0) throw Malformed();
                        value.Append(text, i, end - i);
                        i = end + 1;
                        if (i == text.Length || text[i] != '"') break;
                        value.Append('"');
                        i++;
                    }
                    fields.Add(value.ToString());
                }
                else
                {
                    int start = i;
                    while (i < text.Length && text[i] is not (',' or '\r' or '\n'))
                    {
                        if (text[i] == '"') throw Malformed();
                        i++;
                    }
                    string raw = text[start..i];
                    fields.Add(raw == @"\N" ? null : raw);
                }
                if (i == text.Length) break;
                char separator = text[i++];
                if (separator == ',') continue;
                if (separator is not ('\r' or '\n')) throw Malformed();
                if (separator == '\r' && i < text.Length && text[i] == '\n') i++;
                break;
            }
            if (rows.Count > 0 && fields.Count != rows[0].Length)
                throw new InvalidDataException($"CSV 第 {rows.Count + 1} 条记录的列数与表头不同。");
            rows.Add(fields.ToArray());
        }
        if (rows.Count < 2) throw new InvalidDataException("CSV 需要字段名表头和至少一行数据。");
        return rows;
    }
}
