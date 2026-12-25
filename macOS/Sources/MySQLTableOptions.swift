import Foundation

/// Choices belong to the current server and target schema, not the editor's active database.
struct MySQLTableOptions {
    private(set) var engines: [String] = []
    private(set) var defaultEngine: String?
    private(set) var databaseCharset: String?
    private(set) var databaseCollation: String?
    private(set) var collations: [String: [String]] = [:]
    private(set) var charsetDefaults: [String: String] = [:]
    private(set) var errors: [String] = []

    var charsets: [String] {
        let common = ["utf8mb4", "utf8mb3", "utf8"]
        return common.filter { collations[$0] != nil } + collations.keys.filter { !common.contains($0) }.sorted()
    }

    // Engine, character set and collation names occupy unquoted SQL token positions.
    private static func token(_ value: String?) -> String? {
        guard let value, (1...64).contains(value.utf8.count),
              value.utf8.allSatisfy({ (65...90).contains($0) || (97...122).contains($0) ||
                                      (48...57).contains($0) || $0 == 95 }) else { return nil }
        return value
    }

    static func load(_ db: SQLConnection, schema: String, current: Relation? = nil, databaseOnly: Bool = false) -> Self {
        var options = Self()
        // Read independently so lack of access to one list does not disable the other controls.
        do {
            let result = databaseOnly ? QueryResult() : try db.run("SHOW ENGINES", limit: 512)
            for row in result.rows {
                guard row.count >= 2, let engine = token(row[0]), engine.uppercased() != "PERFORMANCE_SCHEMA",
                      let support = row[1]?.uppercased(), ["YES", "DEFAULT"].contains(support) else { continue }
                if current != nil && ["BLACKHOLE","MEMORY","HEAP","MRG_MYISAM","MERGE",
                                      "FEDERATED","FEDERATEDX","CONNECT","SPIDER","SEQUENCE"].contains(engine.uppercased()) { continue }
                if support == "DEFAULT" && current == nil { options.defaultEngine = engine }
                options.engines.append(engine)
            }
            options.engines.sort()
            if !databaseOnly && options.engines.isEmpty { throw DBError("未返回可用的存储引擎。") }
        } catch { options.errors.append("引擎：" + error.localizedDescription) }

        do {
            let sql: String
            if let current {
                sql = """
                SELECT c.CHARACTER_SET_NAME, t.TABLE_COLLATION, t.ENGINE
                FROM information_schema.TABLES t LEFT JOIN information_schema.COLLATIONS c
                  ON c.COLLATION_NAME=t.TABLE_COLLATION
                WHERE t.TABLE_SCHEMA=\(DBKind.mysql.literal(current.schema)) AND t.TABLE_NAME=\(DBKind.mysql.literal(current.name))
                """
            } else if databaseOnly {
                sql = "SELECT @@character_set_server, @@collation_server"
            } else {
                sql = """
                SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME
                FROM information_schema.SCHEMATA WHERE SCHEMA_NAME=\(DBKind.mysql.literal(schema))
                """
            }
            guard let row = try db.run(sql, limit: 1).rows.first, row.count >= 2,
                  let charset = token(row[0]), let collation = token(row[1]) else {
                throw DBError("未返回数据库默认字符集和排序规则。")
            }
            if current != nil, row.count == 3 { options.defaultEngine = token(row[2]) }
            options.databaseCharset = charset
            options.databaseCollation = collation
        } catch { options.errors.append("数据库默认值：" + error.localizedDescription) }

        do {
            let result = try db.run("SHOW COLLATION", limit: 10000)
            let names = result.columns.map { $0.lowercased() }
            guard let name = names.firstIndex(of: "collation"), let charset = names.firstIndex(of: "charset") else {
                throw DBError("无法识别排序规则列表。")
            }
            let compiled = names.firstIndex(of: "compiled")
            let preferred = names.firstIndex(of: "default")
            for row in result.rows {
                guard row.count == names.count, let rule = token(row[name]), let key = token(row[charset]) else { continue }
                if let compiled, row[compiled]?.uppercased() == "NO" { continue }
                options.collations[key, default: []].append(rule)
                if let preferred, row[preferred]?.uppercased() == "YES" { options.charsetDefaults[key] = rule }
            }
            options.collations = options.collations.mapValues { $0.sorted() }
            if options.collations.isEmpty { throw DBError("未返回可用的排序规则。") }
        } catch { options.errors.append("排序规则：" + error.localizedDescription) }
        return options
    }

    func suffix(engine: String?, charset: String?, collation: String?) throws -> String {
        var sql = ""
        if let engine {
            guard engines.contains(engine) else { throw DBError("请重新选择存储引擎。") }
            sql += " ENGINE=" + engine
        }
        // With no explicit choices, omit both clauses to inherit the database's own collation.
        if charset != nil || collation != nil {
            guard let key = charset ?? databaseCharset, let rules = collations[key] else {
                throw DBError("请重新选择字符集。")
            }
            sql += " DEFAULT CHARSET=" + key
            if let collation {
                guard rules.contains(collation) else { throw DBError("排序规则不属于所选字符集。") }
                sql += " COLLATE=" + collation
            }
        }
        return sql
    }
}
