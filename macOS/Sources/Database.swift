import Foundation
import SQLite3

struct DBError: LocalizedError {
    var errorDescription: String?
    init(_ message: String) { errorDescription = message }
}
struct QueryResult {
    static let byteLimit = 32_000_000
    static let fieldLimit = 1_048_576
    var columns: [String] = []
    var rows: [[String?]] = []
    var affected = 0
    var truncated = false
    var message = ""
    // SQLite allows an integer and its string representation to be distinct keys.
    var sqliteTypes: [[UInt8]] = []
    func sqliteType(_ row: Int, _ column: Int) -> Int32? {
        guard sqliteTypes.indices.contains(row), sqliteTypes[row].indices.contains(column) else { return nil }
        return Int32(sqliteTypes[row][column])
    }
    // Estimated while decoding, so switching tabs never scans every cell.
    // Estimated while decoding, so switching tabs never scans every cell.
    var estimatedBytes = 0
}
protocol SQLConnection: AnyObject {
    // A session job can issue multiple statements. Interrupt alone has no
    // effect between statements, so also check before entering the driver.
    var checkCancellation: (() throws -> Void)? { get set }
    func run(_ sql: String, limit: Int) throws -> QueryResult
    func interrupt()
    func close()
}

enum DBKind: String, Codable, CaseIterable {
    case mysql = "MySQL / MariaDB", postgres = "PostgreSQL", sqlite = "SQLite", sqlServer = "SQL Server"
    var port: Int { self == .sqlServer ? 1433 : (self == .postgres ? 5432 : 3306) }
    func id(_ value: String) -> String {
        if self == .sqlServer { return "[" + value.replacingOccurrences(of: "]", with: "]]") + "]" }
        let q = self == .mysql ? "`" : "\""
        return q + value.replacingOccurrences(of: q, with: q + q) + q
    }
    func literal(_ value: String?) -> String {
        guard let value else { return "NULL" }
        if self == .mysql && (value.contains("'") || value.contains("\\") || value.contains("\0")) {
            // Keep literal coercibility so comparisons use the column's collation.
            return "_utf8mb4 X'" + Data(value.utf8).hex + "'"
        }
        if self == .sqlite && value.contains("\0") { return "CAST(X'\(Data(value.utf8).hex)' AS TEXT)" }
        if self == .sqlServer && value.utf8.contains(0) {
            return "CONVERT(nvarchar(max), 0x" + Data(value.utf16.flatMap { [UInt8(truncatingIfNeeded: $0), UInt8($0 >> 8)] }).hex + ")"
        }
        return (self == .sqlServer ? "N'" : "'") + value.replacingOccurrences(of: "'", with: "''") + "'"
    }
}
extension Data {
    var hex: String {
        let digits = Array("0123456789ABCDEF".utf8)
        var result = [UInt8]()
        result.reserveCapacity(count * 2)
        for byte in self { result.append(digits[Int(byte >> 4)]); result.append(digits[Int(byte & 15)]) }
        return String(decoding: result, as: UTF8.self)
    }
}
struct Profile: Codable {
    var id = UUID().uuidString
    var name = ""
    var kind: DBKind = .mysql
    var host = "127.0.0.1"
    var port = 3306
    var user = "root"
    var database = ""
    var ssl = false
    var readOnly = false
    var savePassword = false
    var environment: String?
    var detail: String { kind == .sqlite ? database : "\(user)@\(host):\(port)" }
    func open(_ password: String) throws -> SQLConnection {
        switch kind {
        case .mysql: return try MySQLConnection(self, password: password)
        case .postgres: return try PostgresConnection(self, password: password)
        case .sqlServer: return try SQLServerConnection(self, password: password)
        case .sqlite: return try SQLiteConnection(self)
        }
    }
}

final class SQLiteConnection: SQLConnection {
    var checkCancellation: (() throws -> Void)?
    private var db: OpaquePointer?
    private let lock = NSLock()
    init(_ profile: Profile, create: Bool = false) throws {
        let flags = profile.readOnly ? SQLITE_OPEN_READONLY : (SQLITE_OPEN_READWRITE | (create ? SQLITE_OPEN_CREATE : 0))
        guard sqlite3_open_v2(profile.database, &db, flags | SQLITE_OPEN_FULLMUTEX, nil) == SQLITE_OK else {
            let reason = error()
            close()
            throw reason
        }
        sqlite3_busy_timeout(db, 4000)
        _ = try run("PRAGMA foreign_keys=ON", limit: 1)
        if profile.readOnly { _ = try run("PRAGMA query_only=ON", limit: 1) }
    }
    private func error() -> DBError { DBError(db.map { String(cString: sqlite3_errmsg($0)) } ?? "SQLite 数据库未打开") }
    func interrupt() { lock.lock(); defer { lock.unlock() }; if let db { sqlite3_interrupt(db) } }
    func close() {
        lock.lock(); defer { lock.unlock() }
        if let db { sqlite3_close_v2(db); self.db = nil }
    }
    deinit { close() }
    // Keep a grid write and its stale-row check in one SQLite transaction.
    // A nested savepoint leaves transactions opened in the SQL editor alone.
    func withGridSavepoint(_ write: () throws -> Int) throws -> Int {
        try checkCancellation?()
        guard let db else { throw error() }
        let name = "grid_" + UUID().uuidString.replacingOccurrences(of: "-", with: "")
        guard sqlite3_exec(db, "SAVEPOINT " + name, nil, nil, nil) == SQLITE_OK else { throw error() }
        do {
            let affected = try write()
            try checkCancellation?()
            guard sqlite3_exec(db, "RELEASE " + name, nil, nil, nil) == SQLITE_OK else { throw error() }
            return affected
        } catch {
            // Cleanup must run even if the session has been cancelled.
            sqlite3_exec(db, "ROLLBACK TO " + name + "; RELEASE " + name, nil, nil, nil)
            throw error
        }
    }
    func run(_ sql: String, limit: Int) throws -> QueryResult {
        try checkCancellation?()
        guard let db else { throw error() }
        guard !sql.utf8.contains(0) else { throw DBError("SQL 中不能包含空字符") }
        var st: OpaquePointer?
        let before = sqlite3_total_changes64(db)
        try sql.withCString { ptr in
            var tail: UnsafePointer<CChar>?
            guard sqlite3_prepare_v2(db, ptr, -1, &st, &tail) == SQLITE_OK else { throw error() }
            if let tail, !String(cString: tail).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                sqlite3_finalize(st)
                throw DBError("一次只能提交一条语句，请使用「运行全部」。")
            }
        }
        guard let st else { return QueryResult() }
        defer { sqlite3_finalize(st) }
        let n = Int32(sqlite3_column_count(st))
        var r = QueryResult(columns: (0..<n).map { String(cString: sqlite3_column_name(st, $0)) })
        // NULL still occupies a String? slot and one sqliteTypes entry. The
        // two row arrays also have their own storage and outer array slots.
        let rowCost = 64 + Int(n) * (MemoryLayout<String?>.stride + MemoryLayout<UInt8>.stride)
        let readOnly = sqlite3_stmt_readonly(st) != 0
        var bytes = 0
        try checkCancellation?()
        while true {
            let rc = sqlite3_step(st)
            if rc == SQLITE_DONE { break }
            guard rc == SQLITE_ROW else { throw error() }
            if r.rows.count >= limit || bytes + rowCost > QueryResult.byteLimit {
                r.truncated = true
                if bytes + rowCost > QueryResult.byteLimit { r.message = "结果超过 32 MB，已限制显示" }
                if readOnly { break }
                continue
            }
            bytes += rowCost
            r.sqliteTypes.append((0..<n).map { UInt8(sqlite3_column_type(st,$0)) })
            let row = (0..<n).map { i -> String? in
                let t = sqlite3_column_type(st, i)
                if t == SQLITE_NULL { return nil }
                // SQLite's default text formatting can round a REAL before
                // export or filtering. Preserve a round-trippable decimal.
                let real = t == SQLITE_FLOAT ? String(sqlite3_column_double(st, i)) : nil
                let count = real?.utf8.count ?? Int(sqlite3_column_bytes(st, i))
                let cost = t == SQLITE_BLOB ? 2 + count * 2 : count
                if count > QueryResult.fieldLimit || bytes + cost > QueryResult.byteLimit {
                    r.truncated = true
                    r.message = "包含过大的字段，已限制显示"
                    let placeholder = "⟨\(count) bytes⟩"
                    bytes += placeholder.utf8.count
                    return placeholder
                }
                bytes += cost
                if let real { return real }
                if t == SQLITE_BLOB { return "0x" + (sqlite3_column_blob(st, i).map { Data(bytes: $0, count: count).hex } ?? "") }
                guard let p = sqlite3_column_text(st, i) else { return "" }
                let text = UnsafeBufferPointer(start: p, count: count)
                if let value = String(bytes: text, encoding: .utf8) { return value }
                r.truncated = true
                r.message = "包含无法按 UTF-8 读取的文本，已限制操作"
                return String(decoding: text, as: UTF8.self)
            }
            r.rows.append(row)
        }
        r.estimatedBytes = bytes + r.columns.reduce(0) { $0 + 16 + $1.utf8.count }
        if sqlite3_total_changes64(db) != before { r.affected = Int(sqlite3_changes64(db)) }
        return r
    }
}

// Every operation on a connection is serialized, including schema reads and closing.
// Only interrupt may run concurrently with a native query.
final class Session {
    let profile: Profile
    let queue = DispatchQueue(label: "MyDBConsole.sql." + UUID().uuidString, qos: .userInitiated)
    private let lock = NSLock()
    private var connection: SQLConnection?
    private var closing = false
    private var current: UUID?
    // Membership covers both queued and running work. A cancel after SQL
    // completion but before delivery on the main thread must be a no-op.
    private var pending = Set<UUID>()
    init(_ profile: Profile) { self.profile = profile }
    func connect(_ password: String, completion: @escaping (Result<[String], Error>) -> Void) {
        queue.async {
            let result = Result { () -> [String] in
                try self.ensureRunning()
                let db = try self.profile.open(password)
                db.checkCancellation = { [weak self] in try self?.ensureRunning() }
                self.lock.lock()
                guard !self.closing else {
                    self.lock.unlock()
                    db.close()
                    throw DBError("操作已取消")
                }
                self.connection = db
                self.lock.unlock()
                return try Catalog.namespaces(db, self.profile)
            }
            DispatchQueue.main.async { completion(result) }
        }
    }
    @discardableResult
    func submit<T>(_ job: @escaping (SQLConnection) throws -> T, completionModes: [RunLoop.Mode]? = nil,
                   then: @escaping (Result<T, Error>) -> Void) -> UUID {
        let token = UUID()
        lock.lock()
        if !closing { pending.insert(token) }
        lock.unlock()
        queue.async {
            let result = Result { () -> T in
                self.lock.lock()
                let stop = self.closing || !self.pending.contains(token)
                let db = self.connection
                self.current = token
                self.lock.unlock()
                defer { self.lock.lock(); self.current = nil; self.pending.remove(token); self.lock.unlock() }
                guard let db, !stop else { throw DBError("操作已取消") }
                return try job(db)
            }
            // Modal windows can run a nested event loop while the main dispatch queue is busy.
            if let completionModes {
                RunLoop.main.perform(inModes: completionModes) { then(result) }
            } else {
                DispatchQueue.main.async { then(result) }
            }
        }
        return token
    }
    func cancel(_ token: UUID, interrupt: Bool = true) {
        lock.lock()
        if pending.remove(token) != nil && interrupt && current == token { connection?.interrupt() }
        lock.unlock()
    }
    func ensureRunning() throws {
        lock.lock(); defer { lock.unlock() }
        if closing || (current.map { !pending.contains($0) } ?? false) { throw DBError("操作已取消") }
    }
    func close() {
        lock.lock()
        guard !closing else { lock.unlock(); return }
        closing = true
        pending.removeAll()
        let db = connection
        lock.unlock()
        db?.interrupt()
        queue.async {
            self.lock.lock()
            self.connection = nil
            self.lock.unlock()
            db?.close()
        }
    }
}

struct Field: Equatable {
    let name: String
    let type: String
    let pk: Bool
    let nullable: Bool
    let defaultValue: String?
    let extra: String
    var comment: String = ""
    var charset: String?
    var collation: String?
    var binary: Bool { ["BINARY","BLOB","BYTEA","GEOMETRY","BIT("].contains { type.uppercased().contains($0) } }
    var generated: Bool { extra.lowercased().contains("generated") && !extra.lowercased().contains("default_generated") }
}
struct Relation: Equatable {
    let schema: String
    let name: String
    var view = false
    var comment: String = ""
    var estimatedRows: Int64?
    var dataLength: Int64?
    var engine: String?
    var createdAt: String?
    var updatedAt: String?
    var collation: String?
    var charset: String?
    static func byteSize(_ dataLength:Int64) -> String {
        var size = Double(dataLength)
        var unit = 0
        let units = ["B","KB","MB","GB","TB","PB","EB"]
        while size >= 1024, unit < units.count - 1 { size /= 1024; unit += 1 }
        let number = size.formatted(.number.precision(.fractionLength(0...2)).locale(Locale(identifier:"en_US")))
        return number + " " + units[unit]
    }
    static func == (lhs: Relation, rhs: Relation) -> Bool {
        lhs.schema == rhs.schema && lhs.name == rhs.name && lhs.view == rhs.view
    }
    func ref(_ kind: DBKind) -> String { kind.id(schema) + "." + kind.id(name) }
}
enum Catalog {
    static func namespaces(_ db: SQLConnection, _ p: Profile) throws -> [String] {
        switch p.kind {
        case .sqlite: return ["main"]
        case .sqlServer:
            return try db.run(SQLServerCatalog.schemas, limit: 10000).rows.compactMap { $0.first ?? nil }
        case .mysql, .postgres:
            let sql = p.kind == .mysql ? "SHOW DATABASES" :
                "SELECT schema_name FROM information_schema.schemata WHERE schema_name NOT LIKE 'pg_toast%' AND schema_name NOT LIKE 'pg_temp%' ORDER BY schema_name <> 'public', schema_name"
            return try db.run(sql, limit: 10000).rows.compactMap { $0.first ?? nil }.sorted { a,b in
                let sys = ["information_schema","performance_schema","sys","mysql","pg_catalog"]
                func rank(_ n:String) -> Int { n == (p.kind == .postgres ? "public" : p.database) ? -1 : (sys.contains(n) ? 1 : 0) }
                return rank(a) == rank(b) ? a < b : rank(a) < rank(b)
            }
        }
    }
    static func use(_ db: SQLConnection, _ k: DBKind, _ schema: String) throws {
        // SQL Server uses [schema].[object] in the database chosen at login.
        guard !schema.isEmpty && (k == .mysql || k == .postgres) else { return }
        _ = try db.run(k == .mysql ? "USE " + k.id(schema) : "SET search_path TO " + k.id(schema), limit: 1)
    }
    static func relations(_ db: SQLConnection, _ k: DBKind, _ schema: String) throws -> [Relation] {
        let sql: String
        switch k {
        case .sqlite:
            sql = "SELECT name,type,NULL FROM main.sqlite_schema WHERE type IN ('table','view') AND name NOT GLOB 'sqlite_*' ORDER BY 1"
        case .mysql:
            sql = """
            SELECT t.TABLE_NAME, t.TABLE_TYPE, t.TABLE_COMMENT, t.TABLE_ROWS, t.DATA_LENGTH,
                   t.ENGINE, t.CREATE_TIME, t.UPDATE_TIME, t.TABLE_COLLATION, c.CHARACTER_SET_NAME
            FROM information_schema.tables t
            LEFT JOIN information_schema.collations c ON c.COLLATION_NAME=t.TABLE_COLLATION
            WHERE t.TABLE_SCHEMA=\(k.literal(schema)) ORDER BY t.TABLE_NAME
            """
        case .sqlServer: sql = SQLServerCatalog.relations(schema)
        case .postgres:
            sql = """
            SELECT t.table_name, t.table_type, pg_catalog.obj_description(c.oid, 'pg_class'),
                   CASE WHEN c.reltuples >= 0 THEN c.reltuples::bigint END, NULL, am.amname
            FROM information_schema.tables t
            JOIN pg_catalog.pg_namespace n ON n.nspname=t.table_schema
            JOIN pg_catalog.pg_class c ON c.relnamespace=n.oid AND c.relname=t.table_name
            LEFT JOIN pg_catalog.pg_am am ON am.oid=c.relam
            WHERE t.table_schema=\(k.literal(schema)) ORDER BY t.table_name
            """
        }
        return try db.run(sql, limit: 50000).rows.compactMap { row in
            guard row.count >= 3, let name = row[0], !name.isEmpty else { return nil }
            let view = row[1]?.uppercased().contains("VIEW") ?? false
            // MySQL uses the literal VIEW as a placeholder in TABLE_COMMENT.
            let comment = k == .mysql && view && row[2] == "VIEW" ? "" : (row[2] ?? "")
            var relation = Relation(schema: schema, name: name, view: view, comment: comment)
            if !view && k != .sqlite && row.count >= 6 {
                relation.estimatedRows = row[3].flatMap(Int64.init)
                relation.dataLength = row[4].flatMap(Int64.init)
                relation.engine = row[5]
            }
            if (k == .mysql || k == .sqlServer) && row.count >= 8 {
                relation.createdAt = row[6]
                relation.updatedAt = row[7]
            }
            if k == .mysql {
                if row.count >= 9 { relation.collation = row[8] }
                if row.count >= 10 { relation.charset = row[9] }
            }
            return relation
        }
    }
    static func fields(_ db: SQLConnection, _ k: DBKind, _ table: Relation) throws -> [Field] {
        let sql: String
        switch k {
        case .sqlite:
            sql = """
            SELECT name, type, pk, "notnull", dflt_value,
                   CASE WHEN hidden>1 THEN 'GENERATED' ELSE '' END, NULL
            FROM pragma_table_xinfo(\(k.literal(table.name)), 'main') WHERE hidden<>1 ORDER BY cid
            """
        case .mysql:
            sql = """
            SELECT COLUMN_NAME, COLUMN_TYPE, COLUMN_KEY, IS_NULLABLE, COLUMN_DEFAULT, EXTRA, COLUMN_COMMENT,
                   CHARACTER_SET_NAME, COLLATION_NAME
            FROM information_schema.columns
            WHERE TABLE_SCHEMA=\(k.literal(table.schema)) AND TABLE_NAME=\(k.literal(table.name))
            ORDER BY ORDINAL_POSITION
            """
        case .sqlServer: sql = SQLServerCatalog.fields(table)
        case .postgres:
            sql = """
            SELECT c.column_name, c.udt_name, CASE WHEN EXISTS (
              SELECT 1 FROM information_schema.table_constraints t JOIN information_schema.key_column_usage m
                ON (t.constraint_schema,t.constraint_name,t.table_name)=(m.constraint_schema,m.constraint_name,m.table_name)
              WHERE t.constraint_type='PRIMARY KEY' AND t.table_schema=c.table_schema AND t.table_name=c.table_name AND m.column_name=c.column_name
            ) THEN 'PRI' ELSE '' END, c.is_nullable, c.column_default, CASE WHEN is_generated='ALWAYS' THEN 'GENERATED' WHEN is_identity='YES' THEN 'IDENTITY' ELSE '' END,
            pg_catalog.col_description(\(k.literal(table.ref(k)))::regclass, c.ordinal_position)
            FROM information_schema.columns c WHERE c.table_schema=\(k.literal(table.schema)) AND c.table_name=\(k.literal(table.name)) ORDER BY c.ordinal_position
            """
        }
        return try db.run(sql, limit: 5000).rows.compactMap { row in
            guard row.count >= 7, let name = row[0], !name.isEmpty else { return nil }
            return Field(name: name, type: row[1] ?? "",
                  pk: k == .sqlite ? (Int(row[2] ?? "") ?? 0) > 0 : row[2] == "PRI",
                  nullable: row[3] == (k == .sqlite ? "0" : "YES"),
                  defaultValue: row[4], extra: row[5] ?? "", comment: row[6] ?? "",
                  charset: row.count > 7 ? row[7] : nil, collation: row.count > 8 ? row[8] : nil)
        }
    }
    static func tableInfo(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> [(String, String)] {
        let sql: String
        switch k {
        case .mysql:
            let filter = "TABLE_SCHEMA=\(k.literal(t.schema)) AND TABLE_NAME=\(k.literal(t.name))"
            if t.view {
                sql = """
                SELECT DEFINER AS "定义者", SECURITY_TYPE AS "安全类型",
                       IS_UPDATABLE AS "可更新", CHECK_OPTION AS "检查选项"
                FROM information_schema.views WHERE \(filter)
                """
            } else {
                sql = """
                SELECT TABLE_ROWS AS "行数（估算）", DATA_LENGTH AS "数据长度", ENGINE AS "引擎",
                       CREATE_TIME AS "创建时间", UPDATE_TIME AS "更新时间", c.CHARACTER_SET_NAME AS "字符集", t.TABLE_COLLATION AS "排序规则",
                       ROW_FORMAT AS "行格式", AVG_ROW_LENGTH AS "平均行长度", MAX_DATA_LENGTH AS "最大数据长度",
                       INDEX_LENGTH AS "索引长度", CHECK_TIME AS "检查时间", AUTO_INCREMENT AS "自动递增值",
                       DATA_FREE AS "可用空间", CREATE_OPTIONS AS "创建选项", TABLE_COMMENT AS "注释"
                FROM information_schema.tables t
                LEFT JOIN information_schema.collations c ON c.COLLATION_NAME=t.TABLE_COLLATION
                WHERE \(filter)
                """
            }
        case .sqlServer: sql = SQLServerCatalog.info(t)
        case .postgres:
            // reltuples is -1 before the first statistics collection. Partitioned parents have no local data.
            let storage = t.view ? "" : """
            CASE WHEN c.reltuples >= 0 THEN c.reltuples::bigint END AS "行数（估算）",
            CASE WHEN c.relkind='r' THEN pg_catalog.pg_table_size(c.oid) END AS "数据长度",
            CASE WHEN c.relkind='r' THEN pg_catalog.pg_indexes_size(c.oid) END AS "索引长度",
            am.amname AS "访问方法",
            """
            sql = """
            SELECT \(storage) pg_catalog.pg_get_userbyid(c.relowner) AS "所有者",
                   pg_catalog.array_to_string(c.reloptions, ', ') AS "创建选项",
                   pg_catalog.obj_description(c.oid, 'pg_class') AS "注释"
            FROM pg_catalog.pg_class c LEFT JOIN pg_catalog.pg_am am ON am.oid=c.relam
            WHERE c.oid=\(k.literal(t.ref(k)))::regclass
            """
        case .sqlite:
            let storage = t.view ? "" : """
            , (SELECT count(*) FROM pragma_index_list(\(k.literal(t.name)), 'main')) AS "索引数",
              CASE wr WHEN 1 THEN '是' ELSE '否' END AS "WITHOUT ROWID",
              CASE strict WHEN 1 THEN '是' ELSE '否' END AS "STRICT"
            """
            sql = """
            SELECT ncol AS "字段数" \(storage)
            FROM pragma_table_list(\(k.literal(t.name))) WHERE schema='main'
            """
        }
        let result = try db.run(sql, limit: 1)
        var properties = [("类型", t.view ? "视图" : "表")]
        guard let row = result.rows.first else { return properties }
        let sizes = ["数据长度", "平均行长度", "最大数据长度", "索引长度", "可用空间"]
        for (label, value) in zip(result.columns, row) {
            var text = value ?? ""
            if let n = Int64(text) {
                let number = n.formatted(.number.locale(Locale(identifier:"en_US")))
                if sizes.contains(label) {
                    text = Relation.byteSize(n) + (n >= 1024 ? " (" + number + ")" : "")
                } else if label == "行数（估算）" { text = number }
            }
            properties.append((label, text.isEmpty ? "—" : text))
        }
        return properties
    }
    static func indexes(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> QueryResult {
        let sql: String
        switch k {
        case .mysql: sql = "SHOW INDEX FROM " + t.ref(k)
        case .sqlServer: sql = SQLServerCatalog.indexes(t)
        case .sqlite: sql = "SELECT name AS 索引名, sql AS 定义 FROM main.sqlite_schema WHERE type='index' AND tbl_name=\(k.literal(t.name))"
        case .postgres: sql = "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname=\(k.literal(t.schema)) AND tablename=\(k.literal(t.name))"
        }
        return try db.run(sql, limit: 1000)
    }
    static func ddl(_ db: SQLConnection, _ k: DBKind, _ t: Relation) throws -> String {
        switch k {
        case .sqlServer: return try SQLServerCatalog.ddl(db, t)
        case .mysql:
            let command = t.view ? "SHOW CREATE VIEW " : "SHOW CREATE TABLE "
            return try db.run(command + t.ref(k), limit: 1).rows.first?[1] ?? ""
        case .sqlite: return try db.run("SELECT sql FROM main.sqlite_schema WHERE name=\(k.literal(t.name))", limit: 1).rows.first?[0] ?? ""
        case .postgres:
            if t.view {
                let definition = try db.run("SELECT definition FROM pg_views WHERE schemaname=\(k.literal(t.schema)) AND viewname=\(k.literal(t.name))",limit:1).rows.first?[0] ?? ""
                return "CREATE VIEW " + t.ref(k) + " AS\n" + definition
            }
            let sql = """
            SELECT pg_get_tabledef FROM (
              SELECT '  ' || quote_ident(a.attname) || ' ' || format_type(a.atttypid, a.atttypmod) ||
                COALESCE(' DEFAULT ' || pg_get_expr(d.adbin,d.adrelid),'') ||
                CASE WHEN a.attnotnull THEN ' NOT NULL' ELSE '' END AS pg_get_tabledef, a.attnum AS pos
              FROM pg_attribute a LEFT JOIN pg_attrdef d ON a.attrelid=d.adrelid AND a.attnum=d.adnum
              WHERE a.attrelid=\(k.literal(t.ref(k)))::regclass AND a.attnum>0 AND NOT a.attisdropped
              UNION ALL SELECT '  ' || pg_get_constraintdef(oid), 9999 FROM pg_constraint WHERE conrelid=\(k.literal(t.ref(k)))::regclass
            ) s ORDER BY pos
            """
            let columns = try db.run(sql, limit: 5000).rows.compactMap{$0[0]}
            return "-- 结构参考，未包含全部 PostgreSQL 属性\nCREATE TABLE " + t.ref(k) + " (\n" + columns.joined(separator:",\n") + "\n)"
        }
    }
}
