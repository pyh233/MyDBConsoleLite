using System.Data;
using System.Globalization;

namespace MyDBConsoleLite;

internal sealed partial class DbSession
{
    private Task<DataTable> CatalogAsync(string sql, CancellationToken ct,
        params (string Name, object Value)[] parameters)
        => RunAsync(async token =>
        {
            var result = (await ReadAsync(sql, 50_000, false, token, parameters))[0];
            if (result.Truncated)
                throw new InvalidOperationException("对象信息超出显示上限，请缩小查询范围。");
            return result.Data;
        }, ct);

    // The SQLite browser exposes main only. Never relabel main's objects as an
    // attached database; explicitly qualified SQL on the connection still works.
    private void CheckCatalog(string schema)
    {
        if (Profile.Kind == DbKind.SQLite && !schema.Equals("main", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SQLite 对象浏览器仅支持 main，请在查询中使用完整的附加数据库名。");
    }

    private Task<DataTable> MetadataAsync(DbObject obj, string sql, CancellationToken ct)
    {
        CheckCatalog(obj.Schema);
        return CatalogAsync(sql, ct, ("@schema", obj.Schema), ("@name", obj.Name));
    }

    public async Task<List<string>> SchemasAsync(CancellationToken ct)
    {
        if (Profile.Kind == DbKind.SQLite) { ct.ThrowIfCancellationRequested(); return ["main"]; }
        var sql = Profile.Kind == DbKind.MySql ? "SHOW DATABASES" :
            Profile.Kind == DbKind.SqlServer ? SqlServer.Schemas : """
            SELECT schema_name FROM information_schema.schemata
            WHERE schema_name NOT LIKE 'pg_toast%' AND schema_name NOT LIKE 'pg_temp%'
            """;
        var table = await CatalogAsync(sql, ct).ConfigureAwait(false);
        string first = Profile.Kind switch
        {
            DbKind.PostgreSql => "public",
            DbKind.SqlServer => "dbo",
            _ => Profile.Database
        };
        int Rank(string name) => name == first ? 0 : name is
            "information_schema" or "performance_schema" or "sys" or "mysql" or "pg_catalog" ? 2 : 1;
        return table.AsEnumerable().Select(row => (string)row[0])
            .OrderBy(Rank).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<DbObject>> ObjectsAsync(string schema, CancellationToken ct)
    {
        CheckCatalog(schema);
        var sql = Profile.Kind switch
        {
            DbKind.SqlServer => SqlServer.Objects,
            DbKind.SQLite => """
                SELECT name, type, NULL FROM main.sqlite_schema
                WHERE type IN ('table','view') AND name NOT GLOB 'sqlite_*' ORDER BY name
                """,
            DbKind.MySql => """
                SELECT TABLE_NAME, TABLE_TYPE, TABLE_COMMENT FROM information_schema.tables
                WHERE TABLE_SCHEMA=@schema ORDER BY TABLE_NAME
                """,
            _ => """
                SELECT t.table_name, t.table_type, pg_catalog.obj_description(c.oid, 'pg_class')
                FROM information_schema.tables t
                JOIN pg_catalog.pg_namespace n ON n.nspname=t.table_schema
                JOIN pg_catalog.pg_class c ON c.relnamespace=n.oid AND c.relname=t.table_name
                WHERE t.table_schema=@schema ORDER BY t.table_name
                """
        };
        var data = Profile.Kind == DbKind.SQLite
            ? await CatalogAsync(sql, ct).ConfigureAwait(false)
            : await CatalogAsync(sql, ct, ("@schema", schema)).ConfigureAwait(false);
        var result = new List<DbObject>(data.Rows.Count);
        foreach (DataRow row in data.Rows)
        {
            bool view = ((string)row[1]).Contains("VIEW", StringComparison.OrdinalIgnoreCase);
            var comment = row[2] as string ?? "";
            if (Profile.Kind == DbKind.MySql && view && comment == "VIEW") comment = "";
            result.Add(new DbObject(schema, (string)row[0], view, comment));
        }
        return result;
    }

    public async Task<DataTable> ObjectListAsync(string schema, CancellationToken ct)
    {
        CheckCatalog(schema);
        var sql = Profile.Kind switch
        {
            DbKind.SqlServer => SqlServer.Tables,
            DbKind.SQLite => """
                SELECT name AS 名称, ncol AS 字段数 FROM pragma_table_list
                WHERE schema=@schema AND type IN ('table','virtual','shadow')
                  AND name NOT GLOB 'sqlite_*' ORDER BY name
                """,
            DbKind.MySql => """
                SELECT TABLE_NAME AS 名称, TABLE_ROWS AS 行, DATA_LENGTH AS 数据长度,
                       ENGINE AS 引擎, CREATE_TIME AS 创建日期, UPDATE_TIME AS 修改日期,
                       TABLE_COLLATION AS 排序规则, TABLE_COMMENT AS 注释,
                       (SELECT c.CHARACTER_SET_NAME FROM information_schema.COLLATIONS c
                        WHERE c.COLLATION_NAME=TABLE_COLLATION) AS 字符集
                FROM information_schema.tables
                WHERE TABLE_SCHEMA=@schema AND TABLE_TYPE NOT LIKE '%VIEW%' ORDER BY TABLE_NAME
                """,
            _ => """
                SELECT t.table_name AS 名称, CASE WHEN c.reltuples>=0 THEN c.reltuples::bigint END AS 行,
                       am.amname AS 引擎, pg_catalog.obj_description(c.oid, 'pg_class') AS 注释
                FROM information_schema.tables t
                JOIN pg_catalog.pg_namespace n ON n.nspname=t.table_schema
                JOIN pg_catalog.pg_class c ON c.relnamespace=n.oid AND c.relname=t.table_name
                LEFT JOIN pg_catalog.pg_am am ON am.oid=c.relam
                WHERE t.table_schema=@schema AND t.table_type <> 'VIEW' ORDER BY t.table_name
                """
        };
        var data = await CatalogAsync(sql, ct, ("@schema", schema)).ConfigureAwait(false);
        if (Profile.Kind == DbKind.MySql)
            foreach (DataRow row in data.Rows)
                if (row[2] is string bytes) row[2] = Size(bytes);
        return data;
    }

    public Task<DataTable> ColumnsAsync(DbObject obj, CancellationToken ct)
        => MetadataAsync(obj, ColumnsSql(), ct);

    private string ColumnsSql() => Profile.Kind switch
        {
            DbKind.SqlServer => SqlServer.Columns,
            DbKind.SQLite => """
                SELECT name AS 字段名, type AS 类型, NULL AS 注释,
                       CASE WHEN pk > 0 THEN '是' ELSE '' END AS 主键,
                       CASE WHEN "notnull"=1 OR pk>0 THEN '否' ELSE '是' END AS 允许空值,
                       dflt_value AS 默认值, CASE hidden WHEN 2 THEN 'VIRTUAL' WHEN 3 THEN 'STORED' END AS 额外
                FROM pragma_table_xinfo(@name, @schema) WHERE hidden<>1 ORDER BY cid
                """,
            DbKind.MySql => """
                SELECT COLUMN_NAME AS 字段名, COLUMN_TYPE AS 类型, COLUMN_COMMENT AS 注释,
                       COLUMN_KEY AS 键, IS_NULLABLE AS 允许空值, COLUMN_DEFAULT AS 默认值, EXTRA AS 额外,
                       CHARACTER_SET_NAME AS 字符集, COLLATION_NAME AS 排序规则
                FROM information_schema.columns
                WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@name ORDER BY ORDINAL_POSITION
                """,
            _ => """
                SELECT a.attname AS 字段名, pg_catalog.format_type(a.atttypid,a.atttypmod) AS 类型,
                       pg_catalog.col_description(c.oid,a.attnum) AS 注释,
                       CASE WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_constraint k
                            WHERE k.conrelid=c.oid AND k.contype='p' AND a.attnum=ANY(k.conkey))
                            THEN '是' ELSE '' END AS 主键,
                       CASE WHEN a.attnotnull THEN '否' ELSE '是' END AS 允许空值,
                       pg_catalog.pg_get_expr(d.adbin,d.adrelid) AS 默认值,
                       CASE WHEN a.attidentity<>'' THEN 'IDENTITY' WHEN a.attgenerated<>'' THEN 'GENERATED' END AS 额外
                FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                JOIN pg_catalog.pg_attribute a ON a.attrelid=c.oid
                LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum
                WHERE n.nspname=@schema AND c.relname=@name AND a.attnum>0 AND NOT a.attisdropped
                ORDER BY a.attnum
                """
        };

    public Task<DataTable> IndexesAsync(DbObject obj, CancellationToken ct)
        => MetadataAsync(obj, Profile.Kind switch
        {
            DbKind.SqlServer => SqlServer.Indexes,
            DbKind.SQLite => """
                SELECT i.name AS 索引名, CASE i."unique" WHEN 1 THEN '是' ELSE '否' END AS 唯一,
                       s.sql AS 定义 FROM pragma_index_list(@name,@schema) i
                LEFT JOIN main.sqlite_schema s ON s.type='index' AND s.name=i.name ORDER BY i.name
                """,
            DbKind.MySql => """
                SELECT INDEX_NAME AS 索引名, COLUMN_NAME AS 字段名, SEQ_IN_INDEX AS 顺序,
                       CASE NON_UNIQUE WHEN 0 THEN '是' ELSE '否' END AS 唯一,
                       INDEX_TYPE AS 类型, INDEX_COMMENT AS 注释
                FROM information_schema.statistics WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@name
                ORDER BY INDEX_NAME, SEQ_IN_INDEX
                """,
            _ => """
                SELECT indexname AS 索引名, indexdef AS 定义 FROM pg_catalog.pg_indexes
                WHERE schemaname=@schema AND tablename=@name ORDER BY indexname
                """
        }, ct);

    public async Task<string> DdlAsync(DbObject obj, CancellationToken ct)
    {
        CheckCatalog(obj.Schema);
        if (Profile.Kind == DbKind.SqlServer)
            return await SqlServerDdlAsync(obj, ct).ConfigureAwait(false);
        DataTable table;
        if (Profile.Kind == DbKind.MySql)
        {
            var verb = obj.IsView ? "SHOW CREATE VIEW " : "SHOW CREATE TABLE ";
            table = await CatalogAsync(verb + Qualified(obj), ct).ConfigureAwait(false);
            return table.Rows.Count > 0 ? (string)table.Rows[0][1] : "";
        }
        if (Profile.Kind == DbKind.SQLite)
        {
            table = await CatalogAsync("""
                SELECT sql FROM main.sqlite_schema WHERE name=@name AND type IN ('table','view')
                """, ct, ("@name", obj.Name)).ConfigureAwait(false);
            return table.Rows.Count > 0 ? table.Rows[0][0] as string ?? "" : "";
        }
        if (obj.IsView)
        {
            table = await MetadataAsync(obj, """
                SELECT definition FROM pg_catalog.pg_views WHERE schemaname=@schema AND viewname=@name
                """, ct).ConfigureAwait(false);
            return table.Rows.Count > 0 ? $"CREATE VIEW {Qualified(obj)} AS\n{table.Rows[0][0]}" : "";
        }
        table = await MetadataAsync(obj, """
            WITH target AS (
                SELECT c.oid FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON c.relnamespace=n.oid
                WHERE n.nspname=@schema AND c.relname=@name
            )
            SELECT '  ' || pg_catalog.quote_ident(a.attname) || ' ' || pg_catalog.format_type(a.atttypid, a.atttypmod) ||
                   CASE WHEN a.attidentity='a' THEN ' GENERATED ALWAYS AS IDENTITY'
                        WHEN a.attidentity='d' THEN ' GENERATED BY DEFAULT AS IDENTITY'
                        WHEN a.attgenerated<>'' THEN ' GENERATED ALWAYS AS (' ||
                            pg_catalog.pg_get_expr(d.adbin,d.adrelid) ||
                            CASE a.attgenerated WHEN 'v' THEN ') VIRTUAL' ELSE ') STORED' END
                        ELSE COALESCE(' DEFAULT ' || pg_catalog.pg_get_expr(d.adbin,d.adrelid),'') END ||
                   CASE WHEN a.attnotnull THEN ' NOT NULL' ELSE '' END AS definition, a.attnum AS pos
            FROM pg_catalog.pg_attribute a JOIN target t ON t.oid=a.attrelid
            LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
            WHERE a.attnum>0 AND NOT a.attisdropped
            UNION ALL
            SELECT '  CONSTRAINT ' || pg_catalog.quote_ident(k.conname) || ' ' ||
                   pg_catalog.pg_get_constraintdef(k.oid), 9999
            FROM pg_catalog.pg_constraint k JOIN target t ON t.oid=k.conrelid WHERE k.contype<>'n'
            ORDER BY pos, definition
            """, ct).ConfigureAwait(false);
        var lines = table.AsEnumerable().Select(row => (string)row[0]);
        return $"-- 结构参考，未包含全部 PostgreSQL 属性\nCREATE TABLE {Qualified(obj)} (\n{string.Join(",\n", lines)}\n);";
    }

    public async Task<DataTable> InfoAsync(DbObject obj, CancellationToken ct)
    {
        string sql = Profile.Kind switch
        {
            DbKind.SqlServer => SqlServer.Info,
            DbKind.SQLite => """
                SELECT ncol AS 字段数, (SELECT count(*) FROM pragma_index_list(@name,@schema)) AS 索引数,
                       CASE wr WHEN 1 THEN '是' ELSE '否' END AS "WITHOUT ROWID",
                       CASE strict WHEN 1 THEN '是' ELSE '否' END AS "STRICT"
                FROM pragma_table_list WHERE schema=@schema AND name=@name
                """,
            DbKind.MySql when obj.IsView => """
                SELECT DEFINER AS 定义者, SECURITY_TYPE AS 安全类型, IS_UPDATABLE AS 可更新, CHECK_OPTION AS 检查选项
                FROM information_schema.views WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@name
                """,
            DbKind.MySql => """
                SELECT TABLE_ROWS AS '行数（估算）', DATA_LENGTH AS 数据长度, ENGINE AS 引擎, CREATE_TIME AS 创建时间,
                       UPDATE_TIME AS 更新时间, TABLE_COLLATION AS 排序规则, ROW_FORMAT AS 行格式,
                       AVG_ROW_LENGTH AS 平均行长度, MAX_DATA_LENGTH AS 最大数据长度, INDEX_LENGTH AS 索引长度,
                       CHECK_TIME AS 检查时间, AUTO_INCREMENT AS 自动递增值, DATA_FREE AS 可用空间,
                       CREATE_OPTIONS AS 创建选项, TABLE_COMMENT AS 注释,
                       (SELECT c.CHARACTER_SET_NAME FROM information_schema.COLLATIONS c
                        WHERE c.COLLATION_NAME=TABLE_COLLATION) AS 字符集
                FROM information_schema.tables WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@name
                """,
            _ => """
                SELECT CASE WHEN c.reltuples>=0 THEN c.reltuples::bigint END AS "行数（估算）",
                       CASE WHEN c.relkind='r' THEN pg_catalog.pg_table_size(c.oid) END AS 数据长度,
                       CASE WHEN c.relkind='r' THEN pg_catalog.pg_indexes_size(c.oid) END AS 索引长度,
                       am.amname AS 访问方法, pg_catalog.pg_get_userbyid(c.relowner) AS 所有者,
                       pg_catalog.array_to_string(c.reloptions, ', ') AS 创建选项,
                       pg_catalog.obj_description(c.oid, 'pg_class') AS 注释
                FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                LEFT JOIN pg_catalog.pg_am am ON am.oid=c.relam
                WHERE n.nspname=@schema AND c.relname=@name
                """
        };
        var data = await MetadataAsync(obj, sql, ct).ConfigureAwait(false);
        var info = new DataTable();
        info.Columns.Add("属性");
        info.Columns.Add("值");
        info.Rows.Add("名称", obj.Name);
        info.Rows.Add("类型", obj.IsView ? "视图" : "表");
        if (data.Rows.Count != 0)
            foreach (DataColumn column in data.Columns)
            {
                var key = column.ColumnName;
                var text = data.Rows[0][column] as string ?? "";
                if (key is "数据长度" or "平均行长度" or "最大数据长度" or "索引长度" or "可用空间")
                    text = Size(text);
                info.Rows.Add(key, text.Length == 0 ? "—" : text);
            }
        return info;
    }

    private static string Size(string bytes)
    {
        if (!double.TryParse(bytes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }
}
