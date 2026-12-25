import Foundation
import SQLite3

enum Transfer {
    private static let formulaPrefixes = CharacterSet(charactersIn: "=+-@＝＋－＠")
    private static let spaces = CharacterSet.whitespacesAndNewlines.union(.controlCharacters)

    private static func formulaRisk(_ value: String) -> Bool {
        for scalar in value.unicodeScalars {
            if scalar == "\t" || scalar == "\r" || scalar == "\n" { return true }
            if spaces.contains(scalar) { continue }
            guard formulaPrefixes.contains(scalar) else { return false }
            // Keep ordinary signed numbers numeric for spreadsheet users.
            if scalar == "+" || scalar == "-", let number = Double(value), number.isFinite {
                return false
            }
            return true
        }
        return false
    }

    static func hasFormulaRisk(_ r: QueryResult) -> Bool {
        r.columns.contains(where: formulaRisk) || r.rows.contains { row in
            row.contains { $0.map(formulaRisk) ?? false }
        }
    }

    static func csv(_ r: QueryResult) -> Data { csv(r, protectFormulas: true) }

    // Export SQL NULL as unquoted \N so quoted empty strings and literal "\N" survive a round trip.
    // Spreadsheet protection changes the actual field value; raw mode is for lossless CSV exchange.
    static func csv(_ r: QueryResult, protectFormulas: Bool) -> Data {
        var output = Data([0xef, 0xbb, 0xbf])
        func write(_ row: [String?]) {
            for (column, value) in row.enumerated() {
                if column > 0 { output.append(44) }
                guard let value else { output.append(contentsOf: [92, 78]); continue }
                output.append(34)
                if protectFormulas && formulaRisk(value) { output.append(39) }
                output.append(contentsOf: value.replacingOccurrences(of: "\"", with: "\"\"").utf8)
                output.append(34)
            }
            output.append(contentsOf: [13, 10])
        }
        write(r.columns)
        for row in r.rows { write(row) }
        return output
    }

    // Duplicate aliases are legal, including aliases that already contain a suffix.
    private static func jsonKeys(_ names: [String]) -> [String] {
        var used = Set<String>()
        var nextSuffix = [String: Int]()
        return names.map { name in
            if used.insert(name).inserted { return name }
            var suffix = nextSuffix[name] ?? 2
            var key: String
            repeat {
                key = name + "_" + String(suffix)
                suffix += 1
            } while !used.insert(key).inserted
            nextSuffix[name] = suffix
            return key
        }
    }

    static func writeJSON(_ result: QueryResult, to destination: URL) throws {
        // Stage on the destination volume. The private directory hides partial
        // data while the file itself inherits the normal permissions for a save.
        let manager = FileManager.default
        let folder = destination.deletingLastPathComponent()
            .appendingPathComponent(".mydbconsole-" + UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: folder, withIntermediateDirectories: false,
                                    attributes: [.posixPermissions: 0o700])
        defer { try? manager.removeItem(at: folder) }
        let temporary = folder.appendingPathComponent("export.json")
        try Data().write(to: temporary, options: .withoutOverwriting)
        let file = try FileHandle(forWritingTo: temporary)
        do {
            try streamJSON(result, to: file)
            try file.synchronize()
            try file.close()
        } catch {
            try? file.close()
            throw error
        }

        if manager.fileExists(atPath: destination.path) {
            let attrs = try manager.attributesOfItem(atPath: destination.path)
            guard attrs[.type] as? FileAttributeType == .typeRegular else {
                throw DBError("请选择普通文件作为导出目标。")
            }
            _ = try manager.replaceItemAt(destination, withItemAt: temporary)
        } else {
            try manager.moveItem(at: temporary, to: destination)
        }
    }

    private static func streamJSON(_ result: QueryResult, to file: FileHandle) throws {
        let keys = jsonKeys(result.columns)
        let options: JSONSerialization.WritingOptions = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let chunkSize = 128 * 1024
        var buffer = Data("[".utf8)
        for (index, row) in result.rows.enumerated() {
            guard row.count == keys.count else { throw DBError("第 \(index + 1) 条数据与表头列数不匹配。") }
            try autoreleasepool {
                var object = Dictionary<String, Any>(minimumCapacity: keys.count)
                for (key, value) in zip(keys, row) {
                    if let value { object[key] = value } else { object[key] = NSNull() }
                }
                // Encode a one-row array to preserve Foundation's nested indentation.
                // Keep the leading newline, omitting the brackets and final newline.
                let encoded = try JSONSerialization.data(withJSONObject: [object], options: options)
                var body = encoded.dropFirst().dropLast()
                if body.last == 10 { body = body.dropLast() }
                if index != 0 { buffer.append(44) }
                if buffer.count + body.count >= chunkSize {
                    try file.write(contentsOf: buffer)
                    buffer.removeAll(keepingCapacity: true)
                }
                if body.count >= chunkSize { try file.write(contentsOf: body) }
                else { buffer.append(body) }
            }
        }
        if result.rows.isEmpty { buffer.append(10) }
        buffer.append(contentsOf: [10, 93])
        try file.write(contentsOf: buffer)
    }

    private static func validate(_ columns: [String]) throws {
        guard !columns.isEmpty else { throw DBError("缺少列名。") }
        var seen = Set<String>()
        for name in columns {
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, !name.contains("\0") else { throw DBError("列名不能为空或包含空字符。") }
            guard seen.insert(trimmed.lowercased()).inserted else { throw DBError("列名重复「\(name)」。") }
        }
    }

    // Byte-level parsing preserves CRLF inside quoted fields and avoids creating an array
    // of Swift Characters for a potentially large file.
    static func parseCSV(_ data: Data) throws -> QueryResult {
        var result = QueryResult()
        var row = [String?]()
        var field = [UInt8]()
        var quoted = false
        var closed = false
        var position = data.startIndex
        if data.starts(with: [0xef, 0xbb, 0xbf]) { position += 3 }

        func finishField() throws {
            guard let string = String(bytes: field, encoding: .utf8) else { throw DBError("CSV 文件必须使用 UTF-8 编码。") }
            row.append(!quoted && string == "\\N" ? nil : string)
            quoted = false
            closed = false
            field.removeAll(keepingCapacity: true)
        }

        func finishLine() throws {
            if row.isEmpty && !quoted && field.isEmpty { return }  // blank separator line
            try finishField()
            if result.columns.isEmpty {
                result.columns = row.map { $0 ?? "" }
                try validate(result.columns)
            } else {
                guard row.count == result.columns.count else {
                    throw DBError("第 \(result.rows.count + 1) 条数据有 \(row.count) 列，表头有 \(result.columns.count) 列。")
                }
                result.rows.append(row)
            }
            row = []
        }

        while position < data.endIndex {
            let byte = data[position]
            position += 1
            if quoted && !closed {
                if byte != 34 { field.append(byte) }
                else if position < data.endIndex && data[position] == 34 {
                    field.append(34)
                    position += 1
                } else { closed = true }
                continue
            }
            switch byte {
            case 13, 10:
                if byte == 13 && position < data.endIndex && data[position] == 10 { position += 1 }
                try finishLine()
            case 44: try finishField()
            case 34:
                guard field.isEmpty && !closed else { throw DBError("CSV 字段中出现了未转义的引号。") }
                quoted = true
            default:
                guard !closed else { throw DBError("CSV 结束引号之后应为逗号或换行符。") }
                field.append(byte)
            }
        }
        guard !quoted || closed else { throw DBError("CSV 中的引号未闭合。") }
        try finishLine()
        try validate(result.columns)
        return result
    }

    static func inserts(_ r: QueryResult, table: Relation, kind k: DBKind) throws -> [String] {
        guard !r.truncated else { throw DBError("数据不完整，不能导出 INSERT 语句。") }
        try validate(r.columns)
        let target = table.ref(k)
        guard !target.contains("\0") else { throw DBError("表名不能包含空字符。") }
        let prefix = "INSERT INTO " + target + " (" + r.columns.map(k.id).joined(separator: ", ") + ") VALUES ("
        return try r.rows.enumerated().map { index, row in
            guard row.count == r.columns.count else { throw DBError("第 \(index + 1) 条数据与表头列数不匹配。") }
            if k == .postgres && row.contains(where: { $0?.contains("\0") == true }) {
                throw DBError("第 \(index + 1) 条数据包含 PostgreSQL 文本不支持的空字符。")
            }
            let values = try row.enumerated().map { column, value -> String in
                guard k == .sqlite else { return k.literal(value) }
                // SQLite may store 1, '1', and X'31' as three distinct keys
                // even in a single column. The declared column type is not enough.
                var error: DBError { DBError("无法完整还原第 \(index + 1) 行、第 \(column + 1) 列的 SQLite 类型。") }
                guard let type = r.sqliteType(index, column) else { throw error }
                switch type {
                case SQLITE_NULL: return "NULL"
                case SQLITE_TEXT: return k.literal(value)
                case SQLITE_INTEGER:
                    guard let value, let number = Int64(value) else { throw error }
                    return String(number)
                case SQLITE_FLOAT:
                    guard let value, let number = Double(value), number.isFinite else { throw error }
                    return String(number)
                case SQLITE_BLOB:
                    guard let value, value.hasPrefix("0x"), value.utf8.count.isMultiple(of: 2),
                          value.dropFirst(2).allSatisfy(\.isHexDigit) else { throw error }
                    return "X'" + value.dropFirst(2) + "'"
                default: throw error
                }
            }
            return prefix + values.joined(separator: ", ") + ");"
        }
    }
}
