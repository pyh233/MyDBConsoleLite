import Foundation

// Metadata lives in the login database. Always qualify objects by schema; never
// change the login's default schema or issue USE on a shared session.
enum SQLServerCatalog {
    private static let kind = DBKind.sqlServer
    static let schemas = """
        SELECT s.name FROM sys.schemas s
        LEFT JOIN sys.database_principals p ON p.principal_id=s.principal_id
        WHERE s.name NOT IN (N'sys', N'INFORMATION_SCHEMA')
          AND (ISNULL(p.is_fixed_role,0)=0 OR p.name<>s.name
               OR EXISTS (SELECT 1 FROM sys.objects o WHERE o.schema_id=s.schema_id AND o.is_ms_shipped=0))
        ORDER BY CASE WHEN s.name=N'dbo' THEN 0 ELSE 1 END, s.name
        """

    private static func objectID(_ t: Relation) -> String {
        "OBJECT_ID(" + kind.literal(t.ref(kind)) + ")"
    }

    private static let objectSource = """
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=o.object_id
             AND ep.minor_id=0 AND ep.name=N'MS_Description'
        LEFT JOIN sys.indexes i ON i.object_id=o.object_id AND i.index_id IN (0,1)
        """
    private static let rowCount = "(SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id=o.object_id AND p.index_id IN (0,1))"

    static func relations(_ schema: String) -> String {
        """
        SELECT o.name, CASE WHEN o.type='V' THEN 'VIEW' ELSE 'TABLE' END,
               CONVERT(nvarchar(4000),ep.value), \(rowCount), NULL, i.type_desc,
               CONVERT(nvarchar(19),o.create_date,120), CONVERT(nvarchar(19),o.modify_date,120)
        \(objectSource)
        WHERE s.name=\(kind.literal(schema)) AND o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY o.name
        """
    }

    static func info(_ t: Relation) -> String {
        """
        SELECT DB_NAME() AS [数据库], s.name AS [架构], \(rowCount) AS [行数（估算）],
               i.type_desc AS [存储类型], CONVERT(nvarchar(19),o.create_date,120) AS [创建时间],
               CONVERT(nvarchar(19),o.modify_date,120) AS [更新时间], CONVERT(nvarchar(4000),ep.value) AS [注释]
        \(objectSource) WHERE o.object_id=\(objectID(t))
        """
    }

    static func fields(_ t: Relation) -> String {
        """
        SELECT c.name,
          CASE WHEN ty.is_user_defined=1 THEN QUOTENAME(SCHEMA_NAME(ty.schema_id))+'.'+QUOTENAME(ty.name)
               WHEN ty.name IN ('varchar','nvarchar','char','nchar','binary','varbinary') THEN
                 ty.name+'('+CASE WHEN c.max_length=-1 THEN 'max'
                                 WHEN ty.name IN ('nvarchar','nchar') THEN CONVERT(varchar(10),c.max_length/2)
                                 ELSE CONVERT(varchar(10),c.max_length) END+')'
               WHEN ty.name IN ('decimal','numeric') THEN ty.name+'('+CONVERT(varchar(3),c.precision)+','+CONVERT(varchar(3),c.scale)+')'
               WHEN ty.name IN ('datetime2','datetimeoffset','time') THEN ty.name+'('+CONVERT(varchar(3),c.scale)+')'
               ELSE ty.name END,
          CASE WHEN pk.key_ordinal>0 THEN 'PRI' ELSE '' END,
          CASE WHEN c.is_nullable=1 THEN 'YES' ELSE 'NO' END,
          OBJECT_DEFINITION(c.default_object_id),
          CASE WHEN c.is_computed=1 THEN 'GENERATED COMPUTED'
               WHEN c.is_identity=1 THEN 'GENERATED IDENTITY'
               WHEN c.system_type_id=189 THEN 'GENERATED ROWVERSION'
               WHEN COLUMNPROPERTY(c.object_id,c.name,'GeneratedAlwaysType')>0 THEN 'GENERATED ALWAYS'
               ELSE '' END,
          CONVERT(nvarchar(4000),ep.value), NULL, c.collation_name,
          pk.key_ordinal, pk.is_descending_key, cc.definition, cc.is_persisted,
          CONVERT(nvarchar(50),ic.seed_value), CONVERT(nvarchar(50),ic.increment_value)
        FROM sys.columns c JOIN sys.types ty ON ty.user_type_id=c.user_type_id
        LEFT JOIN sys.indexes i ON i.object_id=c.object_id AND i.is_primary_key=1
        LEFT JOIN sys.index_columns pk ON pk.object_id=i.object_id AND pk.index_id=i.index_id AND pk.column_id=c.column_id
        LEFT JOIN sys.extended_properties ep ON ep.class=1 AND ep.major_id=c.object_id
             AND ep.minor_id=c.column_id AND ep.name=N'MS_Description'
        LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
        LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
        WHERE c.object_id=\(objectID(t)) ORDER BY c.column_id
        """
    }

    static func indexes(_ t: Relation) -> String {
        """
        SELECT i.name AS [索引名], i.type_desc AS [类型], i.is_primary_key AS [主键], i.is_unique AS [唯一],
               c.name AS [字段], ic.key_ordinal AS [键顺序], ic.is_descending_key AS [降序],
               ic.is_included_column AS [包含列], i.filter_definition AS [筛选条件]
        FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.object_id=\(objectID(t)) AND i.index_id>0 AND i.is_hypothetical=0
        ORDER BY i.index_id,ic.index_column_id
        """
    }

    static func ddl(_ db: SQLConnection, _ t: Relation) throws -> String {
        let unavailable = DBError("无法完整读取对象定义，请检查对象及 VIEW DEFINITION 权限。")
        if t.view {
            let result = try db.run("SELECT OBJECT_DEFINITION(\(objectID(t)))", limit: 1)
            guard !result.truncated, let text = result.rows.first?.first ?? nil else { throw unavailable }
            return text
        }
        // SQL Server has no SHOW CREATE TABLE. Reconstruct a reference only.
        let result = try db.run(fields(t), limit: 5000)
        guard !result.truncated, !result.rows.isEmpty else { throw unavailable }
        var columns = [String]()
        var keys = [(Int, String)]()
        for row in result.rows {
            guard row.count >= 15, let name = row[0], let type = row[1] else { throw unavailable }
            var line = kind.id(name)
            if row[5] == "GENERATED COMPUTED" {
                guard let expression = row[11] else { throw unavailable }
                line += " AS " + expression + (row[12] == "1" ? " PERSISTED" : "")
            } else {
                line += " " + type
                if let collation = row[8] { line += " COLLATE " + kind.id(collation) }
                if row[5] == "GENERATED IDENTITY" {
                    guard let seed = row[13], let step = row[14] else { throw unavailable }
                    line += " IDENTITY(\(seed),\(step))"
                }
                line += row[3] == "YES" ? " NULL" : " NOT NULL"
                if let value = row[4] { line += " DEFAULT " + value }
            }
            if let ordinal = row[9].flatMap(Int.init), ordinal > 0 {
                keys.append((ordinal, kind.id(name) + (row[10] == "1" ? " DESC" : "")))
            }
            columns.append(line)
        }
        if !keys.isEmpty {
            columns.append("PRIMARY KEY (" + keys.sorted { $0.0 < $1.0 }.map(\.1).joined(separator: ", ") + ")")
        }
        return "-- 结构参考，未包含全部索引、约束和特殊属性\nCREATE TABLE " + t.ref(kind) +
            " (\n  " + columns.joined(separator: ",\n  ") + "\n);"
    }
}
