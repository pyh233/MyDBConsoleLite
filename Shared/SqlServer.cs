using System.Data;
using System.Data.Odbc;

namespace MyDBConsoleLite;

internal static class SqlServer
{
    private const string Driver = "ODBC Driver 18 for SQL Server";

    internal static string Database(Profile p) => string.IsNullOrWhiteSpace(p.Database) || p.Database.Contains('\0')
        ? throw new ArgumentException("SQL Server 必须填写目标数据库名。") : p.Database;

    internal static OdbcConnection Connect(Profile p, string password)
    {
        if (string.IsNullOrWhiteSpace(p.Host) || p.Port is < 1 or > 65535 ||
            p.Host.IndexOfAny([';', ',', '\\', '\0']) >= 0 || string.IsNullOrWhiteSpace(p.User))
            throw new ArgumentException("请填写 SQL Server 主机、TCP 端口和 SQL 登录名。命名实例请填写其实际端口。");
        var builder = new OdbcConnectionStringBuilder
        {
            Driver = Driver,
            ["Server"] = $"tcp:{p.Host},{p.Port}",
            ["Database"] = Database(p),
            ["UID"] = p.User,
            ["PWD"] = password,
            ["Encrypt"] = "Yes",
            ["TrustServerCertificate"] = "No",
            ["ApplicationIntent"] = p.ReadOnly ? "ReadOnly" : "ReadWrite",
            ["APP"] = "MyDBConsole Lite"
        };
        return new OdbcConnection(builder.ConnectionString) { ConnectionTimeout = 10 };
    }

    internal static bool MissingDriver(Exception error)
    {
        for (Exception? e = error; e != null; e = e.InnerException)
        {
            if (e is DllNotFoundException or PlatformNotSupportedException) return true;
            if (e is OdbcException odbc && odbc.Errors.Cast<OdbcError>().Any(x =>
                x.SQLState is "IM002" or "IM003" or "IM014" ||
                x.Message.Contains("Can't open lib", StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    internal static string MissingDriverMessage =>
        $"请先安装与应用架构匹配的 Microsoft {Driver}（{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}）。" +
        (OperatingSystem.IsLinux() ? "Linux 还需要 unixODBC。" : "") + "其他数据库无需此组件。";

    // ApplicationIntent controls routing only. Reject unrecognized batches on read-only
    // profiles, including adjacent statements without semicolons. Use a SELECT-only login
    // for server-enforced permissions. T-SQL comments may nest and strings use doubled quotes.
    internal static bool IsQuery(string sql)
    {
        bool start = true, select = false, end = false;
        string previous = "";
        for (int i = 0; i < sql.Length;)
        {
            char ch = sql[i++];
            if (char.IsWhiteSpace(ch)) continue;
            if (ch == '-' && i < sql.Length && sql[i] == '-')
            {
                while (i < sql.Length && sql[i] is not ('\r' or '\n')) i++;
                continue;
            }
            if (ch == '/' && i < sql.Length && sql[i] == '*')
            {
                i++;
                int depth = 1;
                while (depth != 0 && i + 1 < sql.Length)
                {
                    if (sql[i] == '/' && sql[i + 1] == '*') { i += 2; depth++; }
                    else if (sql[i] == '*' && sql[i + 1] == '/') { i += 2; depth--; }
                    else i++;
                }
                if (depth != 0) return false;
                continue;
            }
            if (end) return false;
            if (ch == ';') { end = true; continue; }
            if (char.IsAsciiLetter(ch) || ch == '_')
            {
                int from = i - 1;
                while (i < sql.Length && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                string word = sql[from..i].ToUpperInvariant();
                if (start && word is not ("SELECT" or "WITH")) return false;
                start = false;
                if (word == "SELECT") select = true;
                if (word is "INTO" or "DELETE" or "INSERT" or "UPDATE" or "MERGE" or "TRUNCATE" or
                    "CREATE" or "ALTER" or "DROP" or "EXEC" or "EXECUTE" or "CALL" or "DBCC" or "GO" or
                    "BACKUP" or "RESTORE" or "BULK" or "GRANT" or "REVOKE" or "DENY" or "USE" or "SET" or
                    "BEGIN" or "ENDPOINT" or "COMMIT" or "ROLLBACK" or "SAVE" or "CHECKPOINT" or "KILL" or
                    "RECONFIGURE" or "SHUTDOWN" or "REVERT" or "DECLARE" or "PRINT" or "THROW" or "RAISERROR" or
                    "WAITFOR" or "SEND" or "RECEIVE" or "MOVE" or "WRITETEXT" or "UPDATETEXT" or "OPEN" or
                    "CLOSE" or "DEALLOCATE" or "OPENROWSET" or "OPENDATASOURCE" or "OPENQUERY" or "OPENXML" ||
                    word == "VALUE" && previous == "NEXT") return false;
                previous = word;
                continue;
            }
            if (start || ch is '{' or '}' or '\0') return false;
            previous = "";
            if (ch is not ('\'' or '"' or '[')) continue;
            char close = ch == '[' ? ']' : ch;
            while (true)
            {
                i = sql.IndexOf(close, i);
                if (i < 0) return false;
                i++;
                if (i == sql.Length || sql[i] != close) break;
                i++;
            }
        }
        return select;
    }

    // ODBC binds '?' markers in order. Catalog queries take schema first, object second.
    internal const string Schemas = """
        SELECT s.name FROM sys.schemas AS s
        WHERE s.name = 'dbo' OR EXISTS (
          SELECT 1 FROM sys.objects AS o WHERE o.schema_id=s.schema_id AND o.type IN ('U','V'))
          OR HAS_PERMS_BY_NAME(QUOTENAME(s.name), 'SCHEMA', 'ALTER') = 1
        """;
    internal const string Objects = """
        SELECT o.name, o.type_desc, CONVERT(nvarchar(4000), ep.value)
        FROM sys.objects o JOIN sys.schemas s ON o.schema_id=s.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=o.object_id
            AND ep.minor_id=0 AND ep.name=N'MS_Description'
        WHERE s.name=? AND o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY o.name
        """;
    internal const string Tables = """
        SELECT t.name AS [名称], (SELECT SUM(p.rows) FROM sys.partitions p
               WHERE p.object_id=t.object_id AND p.index_id IN (0,1)) AS [行],
               t.create_date AS [创建日期], t.modify_date AS [修改日期],
               CONVERT(nvarchar(4000), ep.value) AS [注释]
        FROM sys.tables t JOIN sys.schemas s ON t.schema_id=s.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=t.object_id
            AND ep.minor_id=0 AND ep.name=N'MS_Description'
        WHERE s.name=? AND t.is_ms_shipped=0 ORDER BY t.name
        """;
    internal const string Info = """
        SELECT o.create_date AS [创建时间], o.modify_date AS [更新结构时间],
               (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id=o.object_id) AS [字段数],
               (SELECT COUNT(*) FROM sys.indexes i WHERE i.object_id=o.object_id AND i.index_id>0) AS [索引数],
               (SELECT SUM(p.rows) FROM sys.partitions p
                WHERE p.object_id=o.object_id AND p.index_id IN (0,1)) AS [行数（估算）],
               CONVERT(nvarchar(4000), ep.value) AS [注释]
        FROM sys.objects o JOIN sys.schemas s ON o.schema_id=s.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=o.object_id
            AND ep.minor_id=0 AND ep.name=N'MS_Description'
        WHERE s.name=? AND o.name=? AND o.type IN ('U','V')
        """;
    internal const string Columns = """
        SELECT c.name AS [字段名],
          CASE WHEN t.is_user_defined=1 THEN QUOTENAME(SCHEMA_NAME(t.schema_id))+'.'+QUOTENAME(t.name)
               WHEN t.name IN ('char','varchar','binary','varbinary','nchar','nvarchar') THEN
                  t.name+'('+CASE WHEN c.max_length=-1 THEN 'max' ELSE
                     CONVERT(varchar(6), c.max_length / CASE WHEN t.name IN ('nchar','nvarchar') THEN 2 ELSE 1 END) END+')'
               WHEN t.name IN ('decimal','numeric') THEN
                  t.name+'('+CONVERT(varchar(3),c.precision)+','+CONVERT(varchar(3),c.scale)+')'
               WHEN t.name IN ('datetime2','datetimeoffset','time') THEN t.name+'('+CONVERT(varchar(3),c.scale)+')'
               ELSE t.name END AS [类型], CONVERT(nvarchar(4000), ep.value) AS [注释],
          CASE WHEN pk.key_ordinal>0 THEN 'PRI' ELSE '' END AS [键],
          CASE WHEN c.is_nullable=1 THEN 'YES' ELSE 'NO' END AS [允许空值],
          dc.definition AS [默认值],
          CASE WHEN c.is_identity=1 THEN 'IDENTITY' WHEN c.is_computed=1 OR t.name IN ('timestamp','rowversion')
               THEN 'GENERATED' END AS [额外],
          c.collation_name AS [排序规则], cc.definition AS [计算表达式], cc.is_persisted AS [持久化],
          CONVERT(varchar(48),ic.seed_value) AS [起始值], CONVERT(varchar(48),ic.increment_value) AS [步长],
          pk.key_ordinal AS [主键顺序], pk.is_descending_key AS [降序]
        FROM sys.columns c JOIN sys.objects o ON c.object_id=o.object_id
        JOIN sys.schemas s ON s.schema_id=o.schema_id JOIN sys.types t ON t.user_type_id=c.user_type_id
        LEFT JOIN sys.indexes i ON i.object_id=o.object_id AND i.is_primary_key=1
        LEFT JOIN sys.index_columns pk ON pk.object_id=o.object_id AND pk.index_id=i.index_id AND pk.column_id=c.column_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
        LEFT JOIN sys.computed_columns cc ON cc.object_id=o.object_id AND cc.column_id=c.column_id
        LEFT JOIN sys.identity_columns ic ON ic.object_id=o.object_id AND ic.column_id=c.column_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=o.object_id
            AND ep.minor_id=c.column_id AND ep.name=N'MS_Description'
        WHERE s.name=? AND o.name=? AND o.type IN ('U','V') ORDER BY c.column_id
        """;
    internal const string Indexes = """
        SELECT i.name AS [索引名], c.name AS [字段名], ic.key_ordinal AS [顺序],
               CASE WHEN i.is_unique=1 THEN N'是' ELSE N'否' END AS [唯一], i.type_desc AS [类型],
               CASE WHEN ic.is_included_column=1 THEN 'INCLUDE'
                    WHEN ic.is_descending_key=1 THEN 'DESC' ELSE 'ASC' END AS [方向],
               i.filter_definition AS [筛选条件]
        FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id
        JOIN sys.schemas s ON s.schema_id=o.schema_id
        JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=i.object_id AND c.column_id=ic.column_id
        WHERE s.name=? AND o.name=? AND i.index_id>0
        ORDER BY i.name, ic.is_included_column, ic.key_ordinal, ic.index_column_id
        """;
    internal const string ViewDefinition = """
        SELECT m.definition FROM sys.views v JOIN sys.schemas s ON v.schema_id=s.schema_id
        JOIN sys.sql_modules m ON m.object_id=v.object_id WHERE s.name=? AND v.name=?
        """;
    internal const string PageKey = """
        SELECT c.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        CROSS APPLY (SELECT TOP(1) x.index_id FROM sys.indexes x
                     WHERE x.object_id=o.object_id AND x.is_unique=1 AND x.is_disabled=0
                       AND x.is_hypothetical=0 AND x.has_filter=0 AND x.type IN (1,2)
                     ORDER BY x.is_primary_key DESC, x.index_id) chosen
        JOIN sys.index_columns ic ON ic.object_id=o.object_id AND ic.index_id=chosen.index_id
        JOIN sys.columns c ON c.object_id=o.object_id AND c.column_id=ic.column_id
        WHERE s.name=? AND o.name=? AND ic.key_ordinal>0 ORDER BY ic.key_ordinal
        """;
}

internal sealed partial class DbSession
{
    private async Task<string> SqlServerDdlAsync(DbObject obj, CancellationToken ct)
    {
        if (obj.IsView)
        {
            var definition = await MetadataAsync(obj, SqlServer.ViewDefinition, ct).ConfigureAwait(false);
            if (definition.Rows.Count == 0 || definition.Rows[0][0] is not string text)
                throw new InvalidOperationException("视图已加密或当前登录无权查看定义。");
            return text;
        }
        DataTable columns = await ColumnsAsync(obj, ct).ConfigureAwait(false);
        if (columns.Rows.Count == 0) throw new InvalidOperationException("未找到字段，请刷新对象列表。");
        List<string> lines = [];
        var keys = new SortedDictionary<int, string>();
        foreach (DataRow r in columns.Rows)
        {
            string name = Quote((string)r[0]);
            if (r["计算表达式"] is string expression)
            {
                lines.Add($"{name} AS {expression}" + (r["持久化"] is "1" ? " PERSISTED" : ""));
                continue;
            }
            if (r[6] is "GENERATED" && r[1] is not ("timestamp" or "rowversion"))
                throw new InvalidOperationException("当前登录无法查看计算列定义。");
            string line = $"{name} {r[1]}";
            if (r["排序规则"] is string collation) line += " COLLATE " + Quote(collation);
            if (r[6] is "IDENTITY")
            {
                if (r["起始值"] is not string seed || r["步长"] is not string step)
                    throw new InvalidOperationException("当前登录无法查看自增列定义。");
                line += $" IDENTITY({seed},{step})";
            }
            line += r[4] is "NO" ? " NOT NULL" : " NULL";
            if (r[5] is string value) line += " DEFAULT " + value;
            lines.Add(line);
            if (int.TryParse(r["主键顺序"] as string, out int ordinal) && ordinal > 0)
                keys.Add(ordinal, name + (r["降序"] is "1" ? " DESC" : ""));
        }
        if (keys.Count != 0) lines.Add($"PRIMARY KEY ({string.Join(", ", keys.Values)})");
        return $"-- SQL Server 结构参考，未包含非主键索引、外键、检查约束和其他高级属性。\n" +
            $"CREATE TABLE {Qualified(obj)} (\n  {string.Join(",\n  ", lines)}\n);";
    }
}
