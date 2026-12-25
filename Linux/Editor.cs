using System.Xml;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace MyDBConsoleLite;

internal static class SqlEditor
{
    private static readonly HashSet<string> Keywords = new("""
        ADD ALL ALTER ANALYZE AND ANY AS ASC ATTACH AUTO_INCREMENT AUTOINCREMENT BEGIN BETWEEN BIGINT
        BINARY BIT BLOB BOOL BOOLEAN BY BYTEA CALL CASCADE CASE CAST CHANGE CHAR CHARACTER CHARSET CHECK
        CLOB COLLATE COLLATION COLUMN COLUMNS COMMENT COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT
        CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER DATABASE DATABASES DATE DATETIME DECIMAL
        DECLARE DEFAULT DELETE DESC DESCRIBE DETACH DISTINCT DO DOUBLE DROP EACH ELSE END ENGINE ENUM ESCAPE
        EXCEPT EXECUTE EXISTS EXPLAIN FALSE FETCH FILTER FIRST FLOAT FLOAT4 FLOAT8 FOLLOWING FOR FOREIGN
        FROM FULL FUNCTION GENERATED GRANT GROUP HAVING IDENTITY IF IGNORE IN INDEX INDEXES INNER INSERT INT
        INT2 INT4 INT8 INTEGER INTERSECT INTERVAL INTO IS JOIN JSON JSONB KEY KEYS LAST LEFT LIKE ILIKE LIMIT
        LONGBLOB LONGTEXT MATCH MATERIALIZED MEDIUMINT MEDIUMTEXT MONEY NATURAL NO NOT NULL NULLS NUMBER
        NUMERIC NVARCHAR OF OFFSET ON ONLY OR ORDER OUTER OVER PARTITION PRAGMA PRECISION PRIMARY PROCEDURE
        RANGE REAL RECURSIVE REFERENCES REGEXP RELEASE RENAME REPLACE RESTRICT RETURNING RETURNS RIGHT
        ROLLBACK ROW ROWS SAVEPOINT SCHEMA SELECT SERIAL BIGSERIAL SET SHOW SMALLINT START STORED TABLE
        TABLES TABLESPACE TEMP TEMPORARY THEN TEXT TIME TIMESTAMP TIMESTAMPTZ TINYINT TO TRANSACTION TRIGGER
        TRUE TRUNCATE UNION UNIQUE UNSIGNED UPDATE USE USING UUID VACUUM VALUES VARBINARY VARCHAR VARCHAR2
        VARYING VIEW VIRTUAL WHEN WHERE WHILE WINDOW WITH WITHOUT YEAR ZONE
        DATETIME2 DATETIMEOFFSET EXEC GO NCHAR OUTPUT STRICT TOP UNLOGGED UNIQUEIDENTIFIER
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Functions = new("""
        ABS AVG COALESCE CONCAT COUNT DATE_FORMAT DENSE_RANK FORMAT GROUP_CONCAT IFNULL JSON_EXTRACT
        LAG LEAD LENGTH LOWER MAX MIN NOW NULLIF RANK ROUND ROW_NUMBER STRFTIME SUBSTR SUBSTRING SUM TRIM UPPER
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private enum Kind { Word, Number, Literal, Identifier, Comment, Directive, Separator, Other }
    private readonly record struct Token(Kind Kind, int Start, int End);

    internal static TextEditor Create(DbKind dialect, bool readOnly = false)
    {
        var editor = new TextEditor
        {
            FontFamily = new FontFamily("DejaVu Sans Mono, Liberation Mono, Noto Sans Mono CJK SC, Menlo, monospace"),
            FontSize = 14,
            ShowLineNumbers = true,
            LineNumbersForeground = Brush.Parse("#8190A3"),
            Background = Brushes.White,
            Foreground = Brush.Parse("#22334A"),
            Padding = new Thickness(10, 9),
            IsReadOnly = readOnly,
            SyntaxHighlighting = Highlighting(dialect)
        };
        editor.TextArea.TextView.Margin = new Thickness(8, 0, 0, 0);
        editor.Options.ConvertTabsToSpaces = true;
        editor.Options.IndentationSize = 4;
        return editor;
    }

    private static readonly Dictionary<DbKind, IHighlightingDefinition> Definitions = [];
    private static IHighlightingDefinition Highlighting(DbKind dialect)
    {
        if (Definitions.TryGetValue(dialect, out var definition)) return definition;
        string words = string.Concat(Keywords.Select(w => $"<Word>{w}</Word>"));
        string functions = string.Concat(Functions.Select(w => $"<Word>{w}</Word>"));
        string mysql = dialect == DbKind.MySql
            ? """<Span color="Comment"><Begin>\#</Begin></Span>""" : "";
        string brackets = dialect is DbKind.SqlServer or DbKind.SQLite
            ? """<Span begin="\[" end="\]"/>""" : "";
        string xshd = $$"""
            <SyntaxDefinition name="SQL" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Comment" foreground="#758299"/>
              <Color name="String" foreground="#BE3948"/>
              <Color name="Number" foreground="#087E66"/>
              <Color name="Function" foreground="#7044BA"/>
              <Color name="Keyword" foreground="#145FD2" fontWeight="bold"/>
              <RuleSet ignoreCase="true">
                <Span color="Comment"><Begin>--</Begin></Span>
                {{mysql}}
                {{brackets}}
                <Span color="Comment" multiline="true" begin="/\*" end="\*/"/>
                <Span color="String" multiline="true" begin="'" end="'"/>
                <Span begin="&quot;" end="&quot;"/>
                <Span begin="`" end="`"/>
                <Rule color="Number">(?&lt;!\w)(?:0x[\da-f]+|(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?)\b</Rule>
                <Keywords color="Keyword">{{words}}</Keywords>
                <Keywords color="Function">{{functions}}</Keywords>
              </RuleSet>
            </SyntaxDefinition>
            """;
        using var reader = XmlReader.Create(new StringReader(xshd));
        return Definitions[dialect] = HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    // A confirmation aid. Permissions and read-only settings are enforced by the database.
    internal static (bool HasStatement, bool NeedsConfirmation) Inspect(string sql, DbKind dialect)
    {
        if (dialect == DbKind.SqlServer)
        {
            bool hasSql = Scan(sql, dialect).Any(t => t.Kind is not (Kind.Comment or Kind.Separator));
            return (hasSql, hasSql && !SqlServer.IsQuery(sql));
        }
        bool first = true, any = false, show = false;
        foreach (var token in Scan(sql, dialect))
        {
            if (token.Kind == Kind.Comment) continue;
            if (token.Kind == Kind.Separator) { first = true; continue; }
            any = true;
            if (token.Kind == Kind.Directive) return (true, true);
            if (token.Kind == Kind.Word)
            {
                string word = sql[token.Start..token.End].ToUpperInvariant();
                if (first)
                {
                    if (word is not ("SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "WITH" or "VALUES"))
                        return (true, true);
                    show = word == "SHOW";
                }
                if (word == "CREATE" && !show) return (true, true);
                if (word is "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "INTO" or "ALTER"
                    or "DROP" or "TRUNCATE" or "CALL" or "EXECUTE" or "COPY" or "LOAD"
                    or "SETVAL" or "NEXTVAL" or "SET_CONFIG" or "LOAD_EXTENSION") return (true, true);
            }
            else if (first || (dialect == DbKind.MySql && sql.AsSpan(token.Start, token.End - token.Start).Contains('\\')))
                return (true, true);
            first = false;
        }
        return (any, false);
    }

    private static IEnumerable<Token> Scan(string text, DbKind dialect)
    {
        int i = 0, n = text.Length;
        char At(int index) => index < n ? text[index] : '\0';
        static bool Letter(char ch) => ch == '_' || char.IsLetter(ch);
        bool mysql = dialect == DbKind.MySql, pg = dialect == DbKind.PostgreSql;
        while (i < n)
        {
            int start = i;
            char c = text[i++], next = At(i);
            if (char.IsWhiteSpace(c)) continue;
            Kind kind;
            if (c == ';') kind = Kind.Separator;
            else if ((c == '-' && next == '-' && (!mysql || char.IsWhiteSpace(At(i + 1)))) || (mysql && c == '#'))
            {
                while (i < n && text[i] is not ('\r' or '\n')) i++;
                kind = Kind.Comment;
            }
            else if (c == '/' && next == '*')
            {
                i++;
                kind = mysql && (At(i) == '!' || (At(i) == 'M' && At(i + 1) == '!')) ? Kind.Directive : Kind.Comment;
                int depth = 1;
                while (i < n && depth > 0)
                {
                    if (text[i] == '*' && At(i + 1) == '/') { depth--; i += 2; }
                    else if ((pg || dialect == DbKind.SqlServer) && text[i] == '/' && At(i + 1) == '*') { depth++; i += 2; }
                    else i++;
                }
            }
            else if (c is '\'' or '"' || (c == '`' && !pg) || (c == '[' && dialect is DbKind.SQLite or DbKind.SqlServer))
            {
                char close = c == '[' ? ']' : c;
                bool escape = mysql || (pg && c == '\'' && start > 0 && text[start - 1] is 'e' or 'E');
                while (i < n)
                {
                    char current = text[i++];
                    if (current == close)
                    {
                        if (close == ']' && dialect == DbKind.SQLite || At(i) != close) break;
                        i++;
                    }
                    else if (escape && current == '\\' && i < n) i++;
                }
                kind = c == '\'' || (mysql && c == '"') ? Kind.Literal : Kind.Identifier;
            }
            else if (pg && c == '$' && (next == '$' || Letter(next)))
            {
                while (Letter(At(i)) || char.IsAsciiDigit(At(i))) i++;
                if (At(i) == '$')
                {
                    i++;
                    string tag = text[start..i];
                    int end = text.IndexOf(tag, i, StringComparison.Ordinal);
                    i = end < 0 ? n : end + tag.Length;
                    kind = Kind.Literal;
                }
                else kind = Kind.Other;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                if (c == '0' && next is 'x' or 'X')
                {
                    i++;
                    while (char.IsAsciiHexDigit(At(i))) i++;
                }
                else
                {
                    while (char.IsAsciiDigit(At(i))) i++;
                    if (c != '.' && At(i) == '.')
                    {
                        i++;
                        while (char.IsAsciiDigit(At(i))) i++;
                    }
                    if (At(i) is 'e' or 'E')
                    {
                        int k = i + 1;
                        if (At(k) is '+' or '-') k++;
                        if (char.IsAsciiDigit(At(k)))
                        {
                            i = k;
                            while (char.IsAsciiDigit(At(i))) i++;
                        }
                    }
                }
                kind = Kind.Number;
            }
            else if (Letter(c))
            {
                while (Letter(At(i)) || char.IsDigit(At(i)) || At(i) == '$') i++;
                kind = Kind.Word;
            }
            else kind = Kind.Other;
            yield return new Token(kind, start, i);
        }
    }

}
