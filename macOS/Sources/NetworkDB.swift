import Foundation

// Account for the Swift value slots as well as the payload. A large query
// never builds an uncapped Swift array or a buffered client-side result set.
private final class NetworkRows {
    let postgres: Bool
    let limit: Int
    var value = QueryResult()
    private(set) var bytes = 0

    init(postgres: Bool, limit: Int) {
        self.postgres = postgres
        self.limit = limit
    }

    private func text(_ data: UnsafePointer<CChar>, _ count: Int) -> String {
        let raw = UnsafeRawBufferPointer(start: data, count: count)
        return String(decoding: raw, as: UTF8.self)
    }

    func append(_ fields: UnsafeBufferPointer<NDField>, heading: Bool) -> Bool {
        if heading {
            value.columns = fields.map { field in
                field.bytes.map { text($0, field.count) } ?? ""
            }
            return true
        }
        let rowCost = 32 + fields.count * MemoryLayout<String?>.stride
        if value.rows.count >= limit || bytes + rowCost > QueryResult.byteLimit {
            value.truncated = true
            if bytes + rowCost > QueryResult.byteLimit { value.message = "结果超过 32 MB，已限制显示" }
            return false
        }
        bytes += rowCost
        let row = fields.map { field -> String? in
            guard let ptr = field.bytes else { return nil }
            let size = field.count
            let cost = field.binary ? 2 + (postgres ? size : size * 2) : size
            if size > QueryResult.fieldLimit || bytes + cost > QueryResult.byteLimit {
                value.truncated = true
                value.message = "包含过大的字段，已限制显示"
                let placeholder = "⟨\(size) bytes⟩"
                bytes += placeholder.utf8.count
                return placeholder
            }
            bytes += cost
            guard field.binary else { return text(ptr, size) }
            // libpq has already encoded bytea in hex; libmysql hands us raw bytes.
            return "0x" + (postgres ? text(ptr, size) : Data(bytes: ptr, count: size).hex)
        }
        value.rows.append(row)
        return true
    }
}

class NetworkConnection: SQLConnection {
    var checkCancellation: (() throws -> Void)?
    private let postgres: Bool
    private let state = NSCondition()
    private var handle: OpaquePointer?
    private var active = false
    private var cancelling = false

    fileprivate init(_ profile: Profile, password: String, postgres: Bool) throws {
        self.postgres = postgres
        guard (1...65535).contains(profile.port) else { throw DBError("端口必须为 1 到 65535") }
        guard ![profile.host, profile.user, password, profile.database].contains(where: { $0.utf8.contains(0) })
        else { throw DBError("连接参数不能包含空字符") }
        var error = [CChar](repeating: 0, count: 4096)
        let capacity = error.count
        guard let db = nd_open(postgres, profile.host, Int32(profile.port), profile.user, password,
                               profile.database, profile.ssl, profile.readOnly, &error, capacity) else {
            throw DBError(String(cString: error).trimmingCharacters(in: .whitespacesAndNewlines))
        }
        handle = db
    }

    private func begin() throws -> OpaquePointer {
        state.lock()
        defer { state.unlock() }
        guard let handle else { throw DBError("数据库连接已关闭") }
        guard !active else { throw DBError("上一条查询仍在运行") }
        active = true
        return handle
    }

    private func finish() {
        state.lock()
        // Never allow a late cancellation to affect the next query.
        while cancelling { state.wait() }
        active = false
        state.broadcast()
        state.unlock()
    }

    func run(_ sql: String, limit: Int) throws -> QueryResult {
        guard !sql.utf8.contains(0) else { throw DBError("SQL 中不能包含空字符") }
        let db = try begin()
        defer { finish() }
        try checkCancellation?()
        let result = NetworkRows(postgres: postgres, limit: limit)
        var error = [CChar](repeating: 0, count: 4096)
        let capacity = error.count
        var affected: Int64 = 0
        let ok = nd_execute(db, sql, Unmanaged.passUnretained(result).toOpaque(), { context, heading, count, fields in
            guard let context else { return false }
            let target = Unmanaged<NetworkRows>.fromOpaque(context).takeUnretainedValue()
            return target.append(UnsafeBufferPointer(start: fields, count: Int(count)), heading: heading)
        }, &affected, &error, capacity)
        guard ok else {
            throw DBError(String(cString: error).trimmingCharacters(in: .whitespacesAndNewlines))
        }
        result.value.affected = Int(affected)
        result.value.estimatedBytes = result.bytes + result.value.columns.reduce(0) { $0 + 16 + $1.utf8.count }
        return result.value
    }

    func interrupt() {
        state.lock()
        defer { state.unlock() }
        guard active, !cancelling else { return }
        cancelling = true
        DispatchQueue.global(qos: .userInitiated).async { [self] in
            // The active operation pins the handle until finish() can proceed.
            if let handle { nd_interrupt(handle) }
            state.lock()
            cancelling = false
            state.broadcast()
            state.unlock()
        }
    }

    func close() {
        state.lock()
        while active { state.wait() }
        let db = handle
        handle = nil
        state.unlock()
        if let db { nd_close(db) }
    }

    deinit { close() }
}

final class MySQLConnection: NetworkConnection {
    init(_ profile: Profile, password: String) throws {
        try super.init(profile, password: password, postgres: false)
    }
}

final class PostgresConnection: NetworkConnection {
    init(_ profile: Profile, password: String) throws {
        try super.init(profile, password: password, postgres: true)
    }
}
