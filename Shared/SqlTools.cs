using System.Text;
using System.Text.RegularExpressions;

namespace MyDBConsoleLite;

internal sealed record HistoryItem(string Sql, string Schema, string Time);

internal static class SqlTools
{
    // Preserve literals, delimited identifiers, PostgreSQL dollar quotes and comments byte for byte.
    private static readonly Regex Tokens = new("""
        (?<comment>--[^\r\n]*|\#[^\r\n]*|/\*.*?\*/)
        |(?<quoted>'(?:''|\\.|[^'\\])*'|"(?:""|\\.|[^"\\])*"|`(?:``|[^`])*`|\[(?:[^\]]|\]\])*\]|(?<tag>\$\w*\$).*?\k<tag>)
        |(?<word>[\p{L}_][\w$]*)|(?<space>\s+)|(?<other>.)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    internal static string Where(string filter, DbKind kind = DbKind.SQLite)
    {
        filter = filter.Trim();
        if (filter.Length == 0) return "";
        int depth = 0;
        static Exception Invalid() => new ArgumentException("请只输入一个 WHERE 条件，例如 id > 10 AND status = '完成'。");
        if (filter.Length > 8192 || filter.IndexOfAny([';', '\0', '\\', '$', '@']) >= 0 ||
            kind != DbKind.SqlServer && filter.IndexOfAny(['[', ']']) >= 0)
            throw Invalid();
        foreach (Match m in Tokens.Matches(filter))
        {
            if (m.Groups["comment"].Success || m.Value is "'" or "\"" or "`" or "[" or "]") throw Invalid();
            if (m.Value == "(") depth++;
            if (m.Value == ")" && --depth < 0) throw Invalid();
            if (m.Groups["word"].Success && m.Value.ToUpperInvariant() is
                "SELECT" or "WITH" or "INTO" or "UNION" or "DELETE" or "INSERT" or "UPDATE" or "DROP" or
                "CREATE" or "ALTER" or "CALL" or "EXECUTE" or "WHERE" or "ORDER" or "LIMIT" or "OFFSET" or
                "SETVAL" or "NEXTVAL" or "SET_CONFIG" or "LOAD_EXTENSION" or "LOAD_FILE")
                throw Invalid();
        }
        if (depth != 0) throw Invalid();
        return $" WHERE ({filter})";
    }

    public static string Explain(DbKind kind, string sql)
    {
        if (kind == DbKind.SqlServer) throw new NotSupportedException("SQL Server 不支持 EXPLAIN。");
        string query = sql.Trim().TrimEnd(';').TrimEnd();
        bool first = true;
        foreach (Match m in Tokens.Matches(query))
        {
            if (m.Groups["space"].Success || m.Groups["comment"].Success) continue;
            if (m.Value == ";" || first && m.Value.ToUpperInvariant() is not ("SELECT" or "WITH"))
                throw new ArgumentException("请选择一条 SELECT 或 WITH 查询查看执行计划。");
            first = false;
        }
        if (first) throw new ArgumentException("请先输入查询。");
        return (kind == DbKind.SQLite ? "EXPLAIN QUERY PLAN " : "EXPLAIN ") + query;
    }

    // Only replace existing horizontal whitespace. In particular, never join lines after --.
    public static string Format(string sql)
    {
        if (sql.Length > 1_048_576) throw new ArgumentException("请选中一段不超过 1 MB 的 SQL 进行格式化。");
        var result = new StringBuilder(sql.Length);
        bool space = false;
        int depth = 0;
        string previous = "";
        foreach (Match m in Tokens.Matches(sql))
        {
            if (m.Groups["space"].Success)
            {
                if (m.Value.Contains('\n') || m.Value.Contains('\r')) result.Append(m.Value);
                else space = true;
                continue;
            }
            string word = m.Groups["word"].Success ? m.Value.ToUpperInvariant() : m.Value;
            if (space)
            {
                bool line = previous == ";" || depth == 0 && (word is "FROM" or "WHERE" or "GROUP" or
                    "HAVING" or "ORDER" or "LIMIT" or "VALUES" or "SET" or "RETURNING" or "UNION" or
                    "LEFT" or "RIGHT" or "INNER" or "FULL" or "CROSS" ||
                    word == "JOIN" && previous is not ("LEFT" or "RIGHT" or "INNER" or "OUTER" or "FULL" or "CROSS"));
                result.Append(line ? "\n" : " ");
                space = false;
            }
            if (word == "(") depth++;
            if (word == ")") depth--;
            result.Append(m.Value);
            previous = word;
        }
        return result.ToString();
    }
}
