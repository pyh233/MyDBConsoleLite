import Foundation
import Darwin

// Microsoft ODBC Driver 18 uses unixODBC's 64-bit ABI on macOS. SQLWCHAR is
// UTF-16, SQLLEN is pointer-sized and SQLRETURN is a signed short. Resolve
// only this small API, without linking the application to a driver manager.
private typealias Handle = UnsafeMutableRawPointer
private typealias Wide = UnsafeMutablePointer<UInt16>
private typealias Status = Int16
private let environmentHandle: Int16 = 1, connectionHandle: Int16 = 2, statementHandle: Int16 = 3
private let noData: Status = 100
private func succeeded(_ status: Status) -> Bool { status == 0 || status == 1 }

private final class ODBC {
    static let missing = DBError("SQL Server 需要与本机架构一致的 Microsoft ODBC Driver 18 for SQL Server（msodbcsql18）及 unixODBC。请安装并注册驱动后重新连接。其他数据库无需安装。")
    private static let lock = NSLock()
    private static var loaded: ODBC?
    static func load() throws -> ODBC {
        lock.lock()
        defer { lock.unlock() }
        if let loaded { return loaded }
        for prefix in ["/opt/homebrew", "/usr/local"] {
            for name in ["/opt/unixodbc/lib/libodbc.2.dylib", "/lib/libodbc.2.dylib"] {
                if let library = dlopen(prefix + name, RTLD_NOW | RTLD_LOCAL) {
                    if let api = try? ODBC(library) { loaded = api; return api }
                    dlclose(library)
                }
            }
        }
        throw missing
    }

    let alloc: @convention(c) (Int16, Handle?, UnsafeMutablePointer<Handle?>) -> Status
    let free: @convention(c) (Int16, Handle) -> Status
    let setEnv: @convention(c) (Handle, Int32, Handle?, Int32) -> Status
    let setConnect: @convention(c) (Handle, Int32, Handle?, Int32) -> Status
    let getConnect: @convention(c) (Handle, Int32, Handle, Int32, UnsafeMutablePointer<Int32>) -> Status
    let connect: @convention(c) (Handle, Handle?, UnsafePointer<UInt16>, Int16, Wide?, Int16, UnsafeMutablePointer<Int16>?, UInt16) -> Status
    let disconnect: @convention(c) (Handle) -> Status
    let exec: @convention(c) (Handle, UnsafePointer<UInt16>, Int32) -> Status
    let cancel: @convention(c) (Handle) -> Status
    let columns: @convention(c) (Handle, UnsafeMutablePointer<Int16>) -> Status
    let describe: @convention(c) (Handle, UInt16, Wide, Int16, UnsafeMutablePointer<Int16>, UnsafeMutablePointer<Int16>, UnsafeMutablePointer<UInt>, UnsafeMutablePointer<Int16>, UnsafeMutablePointer<Int16>) -> Status
    let fetch: @convention(c) (Handle) -> Status
    let data: @convention(c) (Handle, UInt16, Int16, Handle, Int, UnsafeMutablePointer<Int>) -> Status
    let rowCount: @convention(c) (Handle, UnsafeMutablePointer<Int>) -> Status
    let more: @convention(c) (Handle) -> Status
    let diagnostic: @convention(c) (Int16, Handle, Int16, Wide, UnsafeMutablePointer<Int32>, Wide, Int16, UnsafeMutablePointer<Int16>) -> Status

    private init(_ library: Handle) throws {
        func resolve<T>(_ name: String) throws -> T {
            guard let function = dlsym(library, name) else { throw ODBC.missing }
            return unsafeBitCast(function, to: T.self)
        }
        alloc = try resolve("SQLAllocHandle")
        free = try resolve("SQLFreeHandle")
        setEnv = try resolve("SQLSetEnvAttr")
        setConnect = try resolve("SQLSetConnectAttrW")
        getConnect = try resolve("SQLGetConnectAttrW")
        connect = try resolve("SQLDriverConnectW")
        disconnect = try resolve("SQLDisconnect")
        exec = try resolve("SQLExecDirectW")
        cancel = try resolve("SQLCancel")
        columns = try resolve("SQLNumResultCols")
        describe = try resolve("SQLDescribeColW")
        fetch = try resolve("SQLFetch")
        data = try resolve("SQLGetData")
        rowCount = try resolve("SQLRowCount")
        more = try resolve("SQLMoreResults")
        diagnostic = try resolve("SQLGetDiagRecW")
    }

    // Never forward arbitrary driver text. It may contain the connection
    // string, login name, SQL fragments or actual values from a failed row.
    func check(_ status: Status, _ handle: Handle, type: Int16 = statementHandle) throws {
        if succeeded(status) { return }
        var state = [UInt16](repeating: 0, count: 6)
        var text = [UInt16](repeating: 0, count: 1024)
        var code: Int32 = 0, length: Int16 = 0
        let ok = diagnostic(type, handle, 1, &state, &code, &text, 1024, &length)
        guard succeeded(ok), state.prefix(5).allSatisfy({ (48...57).contains($0) || (65...90).contains($0) })
        else { throw DBError("SQL Server 驱动调用失败，请检查连接和驱动版本。") }
        let id = String(decoding: state.prefix(5), as: UTF16.self)
        let detail = String(decoding: text.prefix(while: { $0 != 0 }), as: UTF16.self).lowercased()
        let message: String
        switch (id, code) {
        case ("IM002", _), ("IM003", _), ("IM014", _): throw ODBC.missing
        case ("HY008", _): throw DBError("操作已取消")
        case ("28000", _), (_, 18456): message = "登录失败，请检查用户名、密码和 SQL 登录权限。"
        case (_, 4060): message = "无法打开指定的数据库，请检查库名和权限。"
        case ("HYT00", _), ("HYT01", _): message = "操作超时，请检查网络、主机和端口。"
        case (_, 102), (_, 156): message = "SQL 语法错误。"
        case (_, 207): message = "列名无效。"
        case (_, 208): message = "对象名称无效，请核对数据库及架构。"
        case (_, 229): message = "权限不足。"
        case (_, 2601), (_, 2627): message = "主键或唯一键重复。"
        case (_, 547): message = "操作违反外键或检查约束。"
        case (_, 1205): message = "事务遇到死锁，已被服务器回滚。"
        default:
            if detail.contains("can't open lib") || detail.contains("driver manager]data source") { throw ODBC.missing }
            if detail.contains("certificate") || detail.contains("ssl provider") {
                message = "TLS 验证失败，请检查证书链和主机名。"
            } else {
                message = type == connectionHandle ? "无法连接，请检查网络、主机、端口和驱动配置。" : "SQL 执行失败。"
            }
        }
        throw DBError("SQL Server · \(message)（SQLSTATE \(id)，错误码 \(code)）")
    }

    func allocate(_ type: Int16, _ parent: Handle? = nil) throws -> Handle {
        var handle: Handle?
        guard succeeded(alloc(type, parent, &handle)), let handle else { throw DBError("无法分配 SQL Server 驱动资源。") }
        return handle
    }
}

final class SQLServerConnection: SQLConnection {
    var checkCancellation: (() throws -> Void)?
    private let api: ODBC
    private let readOnly: Bool
    private var database: String
    private let state = NSCondition()
    private var environment: Handle?
    private var connection: Handle?
    private var statement: Handle?
    private var connected = false
    private var active = false
    private var cancelled = false
    private var cancelling = false

    private static func login(_ profile: Profile, _ password: String) throws -> [UInt16] {
        guard (1...65535).contains(profile.port) else { throw DBError("端口必须为 1 到 65535") }
        guard !profile.database.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              profile.database.utf16.count <= 128 else { throw DBError("请填写 SQL Server 数据库名（最多 128 个字符）。") }
        guard !profile.host.isEmpty, !profile.user.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              !profile.host.contains(where: { $0.isWhitespace || ",;/\\{}".contains($0) }),
              ![profile.host, profile.database, profile.user, password].contains(where: { $0.utf8.contains(0) })
        else { throw DBError("请检查主机名、用户名和连接参数，主机和端口应分别填写。") }
        func quoted(_ value: String) -> String { "{" + value.replacingOccurrences(of: "}", with: "}}") + "}" }
        let server = quoted("tcp:\(profile.host),\(profile.port)")
        let input = "Driver={ODBC Driver 18 for SQL Server};Server=\(server);Encrypt=yes;" +
            "Database=\(quoted(profile.database));UID=\(quoted(profile.user));PWD=\(quoted(password));"
        guard input.utf16.count < 1024 else { throw DBError("SQL Server 连接参数过长。") }
        return Array(input.utf16) + [0]
    }

    init(_ profile: Profile, password: String) throws {
        var login = try Self.login(profile, password)
        defer { _ = login.withUnsafeMutableBytes { memset_s($0.baseAddress!, $0.count, 0, $0.count) } }
        let api = try ODBC.load()
        self.api = api
        readOnly = profile.readOnly
        database = profile.database
        let env = try api.allocate(environmentHandle)
        environment = env
        // SQL_ATTR_ODBC_VERSION, SQL_OV_ODBC3
        try api.check(api.setEnv(env, 200, Handle(bitPattern: 3), 0), env, type: environmentHandle)
        let db = try api.allocate(connectionHandle, env)
        connection = db
        // SQL_ATTR_LOGIN_TIMEOUT and SQL_ATTR_ACCESS_MODE (advisory only).
        try api.check(api.setConnect(db, 103, Handle(bitPattern: 7), 0), db, type: connectionHandle)
        if readOnly { try api.check(api.setConnect(db, 101, Handle(bitPattern: 1), 0), db, type: connectionHandle) }
        try api.check(api.connect(db, nil, login, -3, nil, 0, nil, 0), db, type: connectionHandle)
        connected = true
        try verifyDatabase(db, login: true)
    }

    private func verifyDatabase(_ db: Handle, login: Bool = false) throws {
        // SQL_ATTR_CURRENT_CATALOG is a byte count even for the wide API.
        var actual = [UInt16](repeating: 0, count: 256)
        var count: Int32 = 0
        try api.check(api.getConnect(db, 109, &actual, 512, &count), db, type: connectionHandle)
        let mismatch = DBError("SQL Server 当前数据库与连接设置不一致，请重新连接。")
        guard count > 0, count < 512, count % 2 == 0 else { throw mismatch }
        let name = String(decoding: actual.prefix(Int(count) / 2), as: UTF16.self)
        // Remember the server's spelling. Case-sensitive instances can have
        // two databases that differ only by case.
        if login && name.caseInsensitiveCompare(database) == .orderedSame { database = name }
        guard name.utf16.elementsEqual(database.utf16) else { throw mismatch }
    }

    private func begin() throws -> Handle {
        state.lock()
        defer { state.unlock() }
        guard let connection else { throw DBError("数据库连接已关闭") }
        guard !active else { throw DBError("上一条查询仍在运行") }
        active = true
        cancelled = false
        return connection
    }

    private func ensureRunning() throws {
        state.lock()
        let stopped = cancelled
        state.unlock()
        if stopped { throw DBError("操作已取消") }
        try checkCancellation?()
    }

    func run(_ sql: String, limit: Int) throws -> QueryResult {
        let db = try begin()
        defer { finish() }
        try ensureRunning()
        try SQLServerPolicy.validate(sql, readOnly: readOnly)
        try verifyDatabase(db)
        let st = try api.allocate(statementHandle, db)
        state.lock()
        statement = st
        state.unlock()
        let native = Array(sql.utf16) + [0]
        try ensureRunning()
        let status = api.exec(st, native, -3)
        if status == noData { try ensureRunning(); return QueryResult() }
        try api.check(status, st)
        var result = QueryResult()
        var affected = 0
        var moreResults = false
        repeat {
            try ensureRunning()
            var count: Int16 = 0
            try api.check(api.columns(st, &count), st)
            if count == 0 {
                var rows = 0
                try api.check(api.rowCount(st, &rows), st)
                if rows > 0 { affected += min(rows, Int.max - affected) }
            } else if result.columns.isEmpty {
                result = try readResults(st, count: Int(count), limit: limit)
            } else {
                moreResults = true
            }
            // Advancing past any unread rows also surfaces errors from later
            // statements in a T-SQL batch. Retain only the first tabular result.
            try ensureRunning()
            let next = api.more(st)
            if next == noData { break }
            try api.check(next, st)
        } while true
        try ensureRunning()
        result.affected = affected
        if moreResults { result.message += (result.message.isEmpty ? "" : " · ") + "此批次仅显示首个结果集" }
        return result
    }

    func interrupt() {
        state.lock()
        defer { state.unlock() }
        guard active, !cancelled else { return }
        cancelled = true
        guard statement != nil else { return }
        cancelling = true
        DispatchQueue.global(qos: .userInitiated).async { [self] in
            if let statement { _ = api.cancel(statement) }
            state.lock()
            cancelling = false
            state.broadcast()
            state.unlock()
        }
    }

    private func finish() {
        state.lock()
        while cancelling { state.wait() }
        let st = statement
        statement = nil
        state.unlock()
        if let st { _ = api.free(statementHandle, st) }
        state.lock()
        active = false
        state.broadcast()
        state.unlock()
    }

    func close() {
        state.lock()
        while active { state.wait() }
        let db = connection, env = environment
        connection = nil
        environment = nil
        state.unlock()
        if let db {
            if connected { _ = api.disconnect(db) }
            _ = api.free(connectionHandle, db)
        }
        if let env { _ = api.free(environmentHandle, env) }
    }

    deinit { close() }
}

private extension SQLServerConnection {
    struct ResultLimit: Error {}

    func readResults(_ st: Handle, count: Int, limit: Int) throws -> QueryResult {
        guard (1...4096).contains(count) else { throw DBError("SQL Server 返回的列数无效。") }
        var result = QueryResult()
        var binary = [Bool]()
        var name = [UInt16](repeating: 0, count: 256)
        for index in 1...count {
            var length: Int16 = 0, type: Int16 = 0, scale: Int16 = 0, nullable: Int16 = 0
            var precision: UInt = 0
            try api.check(api.describe(st, UInt16(index), &name, 256, &length, &type, &precision, &scale, &nullable), st)
            guard length >= 0, length < 256 else { throw DBError("SQL Server 返回的列名过长。") }
            let title = String(decoding: name.prefix(Int(length)), as: UTF16.self)
            result.columns.append(title)
            result.estimatedBytes += 16 + title.utf8.count
            // SQL_BINARY, SQL_VARBINARY, SQL_LONGVARBINARY, SQL_SS_UDT
            binary.append([-2, -3, -4, -151].contains(type))
        }
        let rowCost = 32 + MemoryLayout<String?>.stride * count
        var scratch = [UInt16](repeating: 0, count: 8192)
        while true {
            try ensureRunning()
            let status = api.fetch(st)
            if status == noData { break }
            try api.check(status, st)
            if result.rows.count >= limit || result.estimatedBytes + rowCost > QueryResult.byteLimit {
                result.truncated = true
                if result.estimatedBytes + rowCost > QueryResult.byteLimit { result.message = "结果超过 32 MB，已限制显示" }
                break
            }
            let previousSize = result.estimatedBytes
            result.estimatedBytes += rowCost
            var row = [String?]()
            row.reserveCapacity(count)
            do {
                for index in binary.indices {
                    let value = try readValue(st, UInt16(index + 1), binary[index], &scratch, &result)
                    result.estimatedBytes += value?.utf8.count ?? 0
                    guard result.estimatedBytes <= QueryResult.byteLimit else { throw ResultLimit() }
                    row.append(value)
                }
            } catch is ResultLimit {
                // Never publish a partial row or keep fetching placeholders
                // once we have exhausted the whole result's memory budget.
                result.estimatedBytes = previousSize
                result.truncated = true
                result.message = "结果超过 32 MB，已限制显示"
                break
            }
            result.rows.append(row)
        }
        return result
    }

    func readValue(_ st: Handle, _ column: UInt16, _ binary: Bool, _ scratch: inout [UInt16],
                   _ result: inout QueryResult) throws -> String? {
        // SQLGetData returns byte lengths, excluding a wide string's terminator.
        // Keep UTF-16 code units intact across chunks (including embedded NULs).
        let capacity = scratch.count * 2
        let available = capacity - (binary ? 0 : 2)
        var accumulated = Data()
        func oversized() -> String {
            result.truncated = true
            result.message = "包含过大的字段，已限制显示"
            return "⟨字段过大⟩"
        }
        while true {
            var length = 0
            let rc = api.data(st, column, binary ? -2 : -8, &scratch, capacity, &length)
            try api.check(rc, st)
            if length == -1 { return nil } // SQL_NULL_DATA
            let unknown = length == -4 // SQL_NO_TOTAL
            guard length >= 0 || unknown, binary || length % 2 == 0 else { throw DBError("驱动返回了无效的字段长度。") }
            let partial = unknown || length > available
            guard !partial || rc == 1 else { throw DBError("SQL Server 返回了不完整的字段。") }
            let size = partial ? available : length
            let remaining = QueryResult.byteLimit - result.estimatedBytes
            // SQLGetData lets the next column be read without draining an
            // oversized value. Never reserve a driver-provided length.
            let pending = unknown ? size : length
            let fieldLimit = QueryResult.fieldLimit * (binary ? 1 : 2)
            if pending > fieldLimit - accumulated.count { return oversized() }
            let resultLimit = binary ? (remaining - 2) / 2 : remaining * 2
            guard pending <= resultLimit - accumulated.count else { throw ResultLimit() }
            let value: String
            if partial || !accumulated.isEmpty {
                scratch.withUnsafeBytes { accumulated.append(contentsOf: $0.prefix(size)) }
                if partial { try ensureRunning(); continue }
                value = binary ? "0x" + accumulated.hex : accumulated.withUnsafeBytes {
                    String(decoding: $0.bindMemory(to: UInt16.self), as: UTF16.self)
                }
            } else if binary {
                value = scratch.withUnsafeBytes { "0x" + Data($0.prefix(size)).hex }
            } else {
                value = String(decoding: scratch.prefix(size / 2), as: UTF16.self)
            }
            if !binary && value.utf8.count > QueryResult.fieldLimit { return oversized() }
            return value
        }
    }
}

// SQL_ATTR_ACCESS_MODE is advisory. This client guard reduces accidental
// writes; the server login's permissions remain the actual access boundary.
enum SQLServerPolicy {
    private static let blocked: Set<String> = [
        "INTO", "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "CREATE", "ALTER", "DROP",
        "EXEC", "EXECUTE", "GRANT", "DENY", "REVOKE", "SET", "DBCC", "BACKUP", "RESTORE",
        "ENABLE", "DISABLE", "RECONFIGURE", "BULK", "WRITETEXT", "UPDATETEXT", "KILL",
        "SHUTDOWN", "BEGIN", "COMMIT", "ROLLBACK", "SAVE", "DECLARE", "OPEN", "CLOSE",
        "OPENQUERY", "OPENDATASOURCE", "OPENROWSET", "SEND", "RECEIVE", "MOVE", "WAITFOR",
        "CALL", "GO", "RAISERROR", "THROW", "PRINT", "CHECKPOINT", "REVERT"
    ]

    static func validate(_ sql: String, readOnly: Bool) throws {
        let denied = DBError("SQL Server 只读模式仅允许单条 SELECT 或只读 WITH 查询。")
        guard !sql.utf8.contains(0) else { throw DBError("SQL 中不能包含空字符") }
        let bytes = Array(sql.utf8)
        var i = 0, started = false, ended = false, select = false, next = false
        var nesting = 0, combine = false
        func pair(_ a: UInt8, _ b: UInt8) -> Bool { i + 1 < bytes.count && bytes[i] == a && bytes[i+1] == b }
        func word(_ x: UInt8) -> Bool {
            (65...90).contains(x) || (97...122).contains(x) || (48...57).contains(x) || x == 95 || x == 64 || x == 35 || x == 36
        }
        while i < bytes.count {
            let ch = bytes[i]
            if ch <= 32 { i += 1; continue }
            if pair(45, 45) {
                i += 2
                while i < bytes.count && bytes[i] != 10 && bytes[i] != 13 { i += 1 }
                continue
            }
            if pair(47, 42) {
                var depth = 1
                i += 2
                while i < bytes.count && depth > 0 {
                    if pair(47, 42) { depth += 1; i += 2 }
                    else if pair(42, 47) { depth -= 1; i += 2 }
                    else { i += 1 }
                }
                if depth != 0 { throw DBError("SQL 注释未闭合。") }
                continue
            }
            if ch == 59 {
                if started { ended = true }
                i += 1
                continue
            }
            if readOnly && ended { throw denied }
            if ch == 39 || ch == 34 || ch == 91 {
                if readOnly && !started { throw denied }
                let terminator: UInt8 = ch == 91 ? 93 : ch
                var closed = false
                i += 1
                while i < bytes.count {
                    if pair(terminator, terminator) { i += 2 }
                    else if bytes[i] == terminator { i += 1; closed = true; break }
                    else { i += 1 }
                }
                if !closed { throw DBError("SQL 字符串或标识符未闭合。") }
                continue
            }
            if !word(ch) {
                if readOnly && (!started || ch == 123 || ch == 125) { throw denied }
                if ch == 40 { nesting += 1 }
                if ch == 41 { nesting -= 1 }
                i += 1
                continue
            }
            if (48...57).contains(ch) { i += 1; continue }
            let start = i
            while i < bytes.count && word(bytes[i]) { i += 1 }
            let token = String(decoding: bytes[start..<i], as: UTF8.self).uppercased()
            if token == "USE" { throw DBError("此连接已绑定数据库，请另建连接切换数据库。") }
            if !readOnly { continue }
            if !started && token != "SELECT" && token != "WITH" { throw denied }
            if blocked.contains(token) || (next && token == "VALUE") { throw denied }
            next = token == "NEXT"
            started = true
            if nesting == 0 {
                if token == "SELECT" {
                    if select && !combine { throw denied }
                    select = true
                }
                combine = ["UNION", "EXCEPT", "INTERSECT"].contains(token) || (combine && token == "ALL")
            }
        }
        if readOnly && !select { throw denied }
    }
}
