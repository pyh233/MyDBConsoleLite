import Foundation

enum DesignDetails {
    static func load(_ db: SQLConnection, _ k: DBKind, _ t: Relation, _ section: Int) throws -> QueryResult {
        switch section {
        case 1: return try indexes(db, k, t)
        case 2: return try foreignKeys(db, k, t)
        case 3: return try triggers(db, k, t)
        case 4:
            let info = try Catalog.tableInfo(db, k, t)
            return QueryResult(columns: ["字段", "值"], rows: info.map { [$0.0, $0.1] })
        default: throw DBError("无法识别表设计页面。")
        }
    }

    // Keep composite keys in their declared order without GROUP_CONCAT's length limit.
    private static func grouped(_ input: QueryResult, columns: [String], lists: [Int]) throws -> QueryResult {
        guard input.rows.allSatisfy({ $0.count == columns.count }) else { throw DBError("数据库返回的表设计信息不完整。") }
        var result = QueryResult(columns: columns, truncated: input.truncated, message: input.message)
        var start = 0
        while start < input.rows.count {
            var row = input.rows[start]
            var end = start + 1
            while end < input.rows.count, input.rows[end].first == row.first { end += 1 }
            if end > start + 1 {
                let parts = input.rows[start..<end]
                for i in lists {
                    row[i] = parts.map { $0[i] ?? "—" }.joined(separator: ", ")
                }
            }
            result.rows.append(row)
            start = end
        }
        return result
    }

    private static func indexes(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> QueryResult {
        switch k {
        case .sqlServer: return try Catalog.indexes(db,k,t)
        case .mysql:
            // SHOW INDEX exposes functional key parts on MySQL 8. Older MySQL and
            // MariaDB servers can omit Expression and other optional columns.
            var input = try db.run("SHOW INDEX FROM " + t.ref(k), limit: 5000)
            let names = input.columns.map { $0.lowercased() }
            guard ["key_name", "column_name", "seq_in_index", "non_unique"].allSatisfy(names.contains) else {
                throw DBError("数据库未返回完整的索引字段，请检查访问权限。")
            }
            func field(_ row: [String?], _ name: String) -> String? {
                guard let i = names.firstIndex(of: name), row.indices.contains(i) else { return nil }
                return row[i]
            }
            input.rows.sort {
                let left = field($0, "key_name"), right = field($1, "key_name")
                if left == right {
                    return (Int(field($0, "seq_in_index") ?? "") ?? 0) < (Int(field($1, "seq_in_index") ?? "") ?? 0)
                }
                if left == "PRIMARY" { return true }
                if right == "PRIMARY" { return false }
                return (left ?? "") < (right ?? "")
            }
            input.rows = input.rows.map { row in
                let name = field(row, "key_name")
                var column = field(row, "column_name") ?? field(row, "expression") ?? "—"
                if let prefix = field(row, "sub_part") { column += "(\(prefix))" }
                let type = name == "PRIMARY" ? "主键" : (field(row, "non_unique") == "0" ? "唯一" : "普通")
                let order = field(row, "collation")
                return [name, column, type, field(row, "index_type"), order == "A" ? "ASC" : (order == "D" ? "DESC" : "—"),
                        field(row, "index_comment") ?? ""]
            }
            return try grouped(input, columns: ["名称", "字段", "类型", "方法", "排序", "注释"], lists: [1, 4])
        case .postgres:
            let sql = """
            SELECT c.relname,
                   CASE WHEN p.pos>i.indnkeyatts THEN 'INCLUDE ' ELSE '' END || pg_catalog.pg_get_indexdef(i.indexrelid, p.pos, true),
                   CASE WHEN i.indisprimary THEN '主键' WHEN i.indisunique THEN '唯一' ELSE '普通' END,
                   am.amname,
                   CASE WHEN pg_catalog.pg_index_column_has_property(i.indexrelid, p.pos, 'desc') THEN 'DESC'
                        WHEN pg_catalog.pg_index_column_has_property(i.indexrelid, p.pos, 'asc') THEN 'ASC'
                        ELSE '—' END,
                   pg_catalog.pg_get_indexdef(i.indexrelid)
            FROM pg_catalog.pg_index i
            JOIN pg_catalog.pg_class c ON c.oid=i.indexrelid
            JOIN pg_catalog.pg_am am ON am.oid=c.relam
            CROSS JOIN LATERAL pg_catalog.generate_series(1, i.indnatts) AS p(pos)
            WHERE i.indrelid=\(k.literal(t.ref(k)))::regclass
            ORDER BY i.indisprimary DESC, c.relname, p.pos
            """
            return try grouped(db.run(sql, limit: 5000), columns: ["名称", "字段", "类型", "方法", "排序", "SQL"], lists: [1, 4])
        case .sqlite:
            let sql = """
            SELECT i.name, COALESCE(x.name, CASE x.cid WHEN -2 THEN '表达式' ELSE 'rowid' END),
                   CASE WHEN i.origin='pk' THEN '主键' WHEN i."unique" THEN '唯一' ELSE '普通' END,
                   CASE WHEN x."desc" THEN 'DESC' ELSE 'ASC' END, x.coll, s.sql
            FROM pragma_index_list(\(k.literal(t.name)), \(k.literal(t.schema))) i
            CROSS JOIN pragma_index_xinfo(i.name, \(k.literal(t.schema))) x
            LEFT JOIN \(k.id(t.schema)).sqlite_schema s ON s.type='index' AND s.name=i.name
            WHERE x."key"=1 ORDER BY i.origin='pk' DESC, i.name, x.seqno
            """
            return try grouped(db.run(sql, limit: 5000), columns: ["名称", "字段", "类型", "排序", "排序规则", "SQL"], lists: [1, 3, 4])
        }
    }

    private static func foreignKeys(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> QueryResult {
        let sql: String
        switch k {
        case .sqlServer:
            sql = """
            SELECT fk.name, COL_NAME(fc.parent_object_id,fc.parent_column_id), OBJECT_SCHEMA_NAME(fc.referenced_object_id),
                   OBJECT_NAME(fc.referenced_object_id), COL_NAME(fc.referenced_object_id,fc.referenced_column_id),
                   fk.update_referential_action_desc, fk.delete_referential_action_desc
            FROM sys.foreign_keys fk JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=fk.object_id
            WHERE fk.parent_object_id=OBJECT_ID(\(k.literal(t.ref(k)))) ORDER BY fk.name, fc.constraint_column_id
            """
        case .mysql:
            sql = """
            SELECT f.CONSTRAINT_NAME, f.COLUMN_NAME, f.REFERENCED_TABLE_SCHEMA,
                   f.REFERENCED_TABLE_NAME, f.REFERENCED_COLUMN_NAME, r.UPDATE_RULE, r.DELETE_RULE
            FROM information_schema.key_column_usage f
            LEFT JOIN information_schema.referential_constraints r
              ON r.CONSTRAINT_SCHEMA=f.CONSTRAINT_SCHEMA AND r.TABLE_NAME=f.TABLE_NAME
             AND r.CONSTRAINT_NAME=f.CONSTRAINT_NAME
            WHERE f.TABLE_SCHEMA=\(k.literal(t.schema)) AND f.TABLE_NAME=\(k.literal(t.name))
              AND f.REFERENCED_TABLE_NAME IS NOT NULL
            ORDER BY f.CONSTRAINT_NAME, f.ORDINAL_POSITION
            """
        case .postgres:
            func rule(_ field: String) -> String {
                "CASE \(field) WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END"
            }
            sql = """
            SELECT f.conname, a.attname, n.nspname, c.relname, b.attname,
                   \(rule("f.confupdtype")), \(rule("f.confdeltype"))
            FROM pg_catalog.pg_constraint f
            JOIN pg_catalog.pg_class c ON c.oid=f.confrelid
            JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL pg_catalog.generate_subscripts(f.conkey, 1) AS p(pos)
            JOIN pg_catalog.pg_attribute a ON a.attrelid=f.conrelid AND a.attnum=f.conkey[p.pos]
            JOIN pg_catalog.pg_attribute b ON b.attrelid=f.confrelid AND b.attnum=f.confkey[p.pos]
            WHERE f.contype='f' AND f.conrelid=\(k.literal(t.ref(k)))::regclass
            ORDER BY f.conname, p.pos
            """
        case .sqlite:
            sql = """
            SELECT f.id, f."from", \(k.literal(t.schema)), f."table", COALESCE(f."to", p.name),
                   f.on_update, f.on_delete
            FROM pragma_foreign_key_list(\(k.literal(t.name)), \(k.literal(t.schema))) f
            LEFT JOIN pragma_table_info(f."table", \(k.literal(t.schema))) p
              ON f."to" IS NULL AND p.pk=f.seq+1
            ORDER BY f.id, f.seq
            """
        }
        let headers = [k == .sqlite ? "编号" : "名称", "字段", k == .postgres || k == .sqlServer ? "引用模式" : "引用数据库",
                       "引用表", "引用字段", "更新时", "删除时"]
        return try grouped(db.run(sql, limit: 5000), columns: headers, lists: [1, 4])
    }

    private static func triggers(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> QueryResult {
        let sql: String
        switch k {
        case .sqlServer:
            sql = """
            SELECT name AS [名称], is_disabled AS [已禁用], is_instead_of_trigger AS [替代执行],
                   OBJECT_DEFINITION(object_id) AS [SQL] FROM sys.triggers
            WHERE parent_id=OBJECT_ID(\(k.literal(t.ref(k)))) ORDER BY name
            """
        case .mysql:
            sql = """
            SELECT TRIGGER_NAME AS "名称", ACTION_TIMING AS "时机", EVENT_MANIPULATION AS "事件",
                   ACTION_ORIENTATION AS "级别", DEFINER AS "定义者", ACTION_STATEMENT AS "SQL"
            FROM information_schema.triggers
            WHERE EVENT_OBJECT_SCHEMA=\(k.literal(t.schema)) AND EVENT_OBJECT_TABLE=\(k.literal(t.name))
            ORDER BY TRIGGER_NAME
            """
        case .postgres:
            sql = """
            SELECT tgname AS "名称",
                   CASE WHEN tgtype & 2 <> 0 THEN 'BEFORE' WHEN tgtype & 64 <> 0 THEN 'INSTEAD OF' ELSE 'AFTER' END AS "时机",
                   pg_catalog.concat_ws(' / ', CASE WHEN tgtype & 4 <> 0 THEN 'INSERT' END,
                     CASE WHEN tgtype & 8 <> 0 THEN 'DELETE' END, CASE WHEN tgtype & 16 <> 0 THEN 'UPDATE' END,
                     CASE WHEN tgtype & 32 <> 0 THEN 'TRUNCATE' END) AS "事件",
                   CASE WHEN tgtype & 1 <> 0 THEN 'ROW' ELSE 'STATEMENT' END AS "级别",
                   pg_catalog.pg_get_triggerdef(oid, true) AS "SQL"
            FROM pg_catalog.pg_trigger
            WHERE tgrelid=\(k.literal(t.ref(k)))::regclass AND NOT tgisinternal ORDER BY tgname
            """
        case .sqlite:
            sql = """
            SELECT name AS "名称", sql AS "SQL" FROM \(k.id(t.schema)).sqlite_schema
            WHERE type='trigger' AND tbl_name=\(k.literal(t.name)) ORDER BY name
            """
        }
        var result = try db.run(sql, limit: 5000)
        if k == .mysql && result.rows.isEmpty && result.message.isEmpty {
            result.message = "没有可见的触发器。查看触发器需要该表的 TRIGGER 权限。"
        }
        return result
    }
}
