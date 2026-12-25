import Foundation

struct DesignColumn: Equatable {
    var original: Field?
    var name: String
    var type: String
    var nullable: Bool
    var pk: Bool
    var comment: String
    var defaultValue: String?
    var autoIncrement: Bool

    init(_ source: Field? = nil) {
        original = source
        name = source?.name ?? ""
        type = source?.type ?? "VARCHAR(255)"
        nullable = source?.nullable ?? true
        pk = source?.pk ?? false
        comment = source?.comment ?? ""
        defaultValue = source?.defaultValue
        autoIncrement = source?.extra.lowercased().contains("auto_increment") ?? false
    }

    fileprivate var definitionChanged: Bool {
        guard let original else { return true }
        return type != original.type || nullable != original.nullable || defaultValue != original.defaultValue ||
            autoIncrement != DesignColumn(original).autoIncrement
    }
}

extension DBKind {
    static let sqlServerTypes = ["BIGINT", "INT", "SMALLINT", "TINYINT", "BIT", "DECIMAL(12,2)", "FLOAT",
                                 "DATE", "DATETIME2(3)", "DATETIMEOFFSET", "TIME", "NVARCHAR(255)", "VARCHAR(255)",
                                 "VARBINARY(256)", "UNIQUEIDENTIFIER"]
}

enum DesignSQL {
    static func changes(_ kind: DBKind, table: Relation, original: [Field], columns: [DesignColumn],
                        ddl: String, comment: String) throws -> String {
        guard !table.view else { throw DBError("视图不支持设计表。") }
        guard !columns.isEmpty else { throw DBError("请至少保留一个字段。") }
        let ref = table.ref(kind)
        func key(_ name: String) -> String { kind == .postgres ? name : name.lowercased() }
        let existing = Set(original.map { key($0.name) })
        var names = Set<String>()
        for (i, column) in columns.enumerated() {
            let name = column.name
            guard !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, !name.contains("\0") else {
                throw DBError("请填写第 \(i + 1) 行的字段名。")
            }
            guard names.insert(key(name)).inserted else { throw DBError("字段「\(name)」重复。") }
            if existing.contains(key(name)), column.original.map({ key($0.name) }) != key(name) {
                throw DBError("原字段「\(name)」仍占用该名称，请分两次更改。")
            }
        }
        let kept = columns.compactMap { $0.original?.name }
        let retained = Set(kept)
        guard original.map(\.name).filter(retained.contains) == kept else {
            throw DBError("原字段顺序或来源不匹配，请刷新后重试。")
        }
        let dropped = original.filter { !retained.contains($0.name) }
        if kind == .mysql {
            return try mysql(table: table, original: original, columns: columns, dropped: dropped, ddl: ddl, comment: comment)
        }

        var statements: [String] = []
        var added = false
        for column in columns {
            let id = kind.id(column.name)
            if let field = column.original {
                if kind == .sqlServer {
                    guard column == DesignColumn(field) || (!field.pk && !field.generated && field.name == column.name &&
                          field.defaultValue == column.defaultValue && column.pk == field.pk && !column.autoIncrement) else {
                        throw DBError("SQL Server 现有普通字段仅支持修改类型和可空性。")
                    }
                    if column.definitionChanged {
                        let type = try checkedType(column.type)
                        var definition = type
                        if let collation = field.collation,
                           type.range(of: #"(?i)^(?:n?var)?(?:n?char)\b"#,options:.regularExpression) != nil {
                            guard matches(collation, "[A-Za-z0-9_]+") else { throw DBError("无法保留此字段的排序规则，请使用 SQL 编辑器。") }
                            definition += " COLLATE " + collation
                        }
                        definition += column.nullable ? " NULL" : " NOT NULL"
                        statements.append("ALTER TABLE \(ref) ALTER COLUMN \(id) \(definition);")
                    }
                    continue
                }
                guard !added, !column.definitionChanged, field.pk == column.pk else {
                    throw DBError("此数据库支持在末尾添加字段、改名或删除字段。其他结构更改请使用 SQL 编辑器。")
                }
                if field.name != column.name {
                    statements.append("ALTER TABLE \(ref) RENAME COLUMN \(kind.id(field.name)) TO \(id);")
                }
            } else {
                added = true
                guard !column.autoIncrement, !column.pk else { throw DBError("添加主键或自增字段请使用 SQL 编辑器。") }
                var definition = try checkedType(column.type)
                if !column.nullable { definition += " NOT NULL" }
                else if kind == .sqlServer { definition += " NULL" }
                if let value = column.defaultValue {
                    guard matches(value, #"(?i)(?:[-+]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)|TRUE|FALSE|NULL|CURRENT_(?:DATE|TIME|TIMESTAMP)|'(?:[^']|'')*')"#) else {
                        throw DBError("字段「\(column.name)」的默认值应为数字、带单引号的文本、布尔值或时间常量。")
                    }
                    if kind == .sqlServer && ["TRUE","FALSE","CURRENT_DATE","CURRENT_TIME"].contains(value.uppercased()) {
                        throw DBError("请使用 SQL Server 支持的默认值，例如 0、1 或 CURRENT_TIMESTAMP。")
                    }
                    definition += " DEFAULT " + (kind == .sqlServer && value.hasPrefix("'") ? "N" : "") + value
                }
                let add = kind == .sqlServer ? "ADD" : "ADD COLUMN"
                statements.append("ALTER TABLE \(ref) \(add) \(id) \(definition);")
            }
            if column.comment != (column.original?.comment ?? "") {
                guard kind == .postgres else { throw DBError("SQLite 不支持字段注释。") }
                let text = kind.literal(column.comment.isEmpty ? nil : column.comment)
                statements.append("COMMENT ON COLUMN \(ref).\(id) IS \(text);")
            }
        }
        for field in dropped {
            if kind == .sqlServer && (field.pk || field.generated) { throw DBError("请在 SQL 编辑器中检查主键或生成列的删除操作。") }
            if kind == .sqlite && field.pk { throw DBError("SQLite 不能直接删除主键字段，请在 SQL 编辑器中重建表。") }
            statements.append("ALTER TABLE \(ref) DROP COLUMN \(kind.id(field.name));")
        }
        if table.comment != comment {
            guard kind == .postgres else { throw DBError("SQLite 不支持表注释。") }
            statements.append("COMMENT ON TABLE \(ref) IS \(kind.literal(comment.isEmpty ? nil : comment));")
        }
        return statements.joined(separator: "\n")
    }

    private static func matches(_ text: String, _ pattern: String) -> Bool {
        !text.contains("\0") && text.range(of: #"\A(?:"# + pattern + #")\z"#, options: .regularExpression) != nil
    }

    // Only a type is accepted here. Constraints and extra ALTER clauses are built separately.
    private static func checkedType(_ raw: String) throws -> String {
        let type = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let scalar = #"(?i)(?:[a-z][a-z0-9_]*|DOUBLE +PRECISION|CHARACTER +VARYING)(?: *\( *[0-9]+ *(?:, *[0-9]+ *)?\))?(?: +(?:UNSIGNED|SIGNED|WITH(?:OUT)? +TIME +ZONE))?(?: +ZEROFILL)?(?:\[\])*"#
        let choices = #"(?i)(?:ENUM|SET) *\( *'(?:[^'\\]|'')*'(?: *, *'(?:[^'\\]|'')*')* *\)"#
        guard matches(type, scalar) || matches(type, choices) else {
            throw DBError("请填写有效的数据类型，例如 VARCHAR(255) 或 DECIMAL(12,2)。")
        }
        return type
    }

    private static func mysqlText(_ value: String) throws -> String {
        // Backslash quoting depends on the session's NO_BACKSLASH_ESCAPES setting.
        guard !value.contains("\0"), !value.contains("\\") else {
            throw DBError("注释或默认值含反斜杠或空字符，请在 SQL 编辑器中按当前 SQL 模式转义。")
        }
        return "'" + value.replacingOccurrences(of: "'", with: "''") + "'"
    }

    private static func mysqlDefault(_ value: String, type: String) throws -> String {
        let base = type.split { $0.isWhitespace || $0 == "(" }.first?.uppercased()
        if ["TIMESTAMP", "DATETIME", "DATE", "TIME"].contains(base),
           matches(value, #"(?i)(?:CURRENT_TIMESTAMP|CURRENT_DATE|CURRENT_TIME|NOW)(?:\([0-6]?\))?"#) {
            return value
        }
        if base == "BIT", matches(value, #"(?i)b'[01]+'"#) { return value }
        if ["BOOL", "BOOLEAN", "TINYINT"].contains(base), matches(value, #"(?i)TRUE|FALSE"#) { return value }
        return try mysqlText(value)
    }

    // Split canonical SHOW CREATE definitions only at top-level spaces and commas.
    // Keep quoted text, ENUM lists and parenthesized default expressions together.
    private static func definitions(_ ddl: String) -> [String: [String]] {
        let source = ddl as NSString
        var result: [String: [String]] = [:]
        var depth = 0, done = false
        var words = [String]()
        var span: NSRange?
        func finishWord() {
            if let span { words.append(source.substring(with: span)) }
            span = nil
        }
        lexSQL(ddl) { token in
            guard !done else { return }
            if depth == 0 {
                if token.word == "(" { depth = 1 }
                return
            }
            if depth == 1 && (token.word == "," || token.word == ")") {
                finishWord()
                if let key = words.first { result[key] = Array(words.dropFirst()) }
                words.removeAll()
                done = token.word == ")"
                return
            }
            if depth == 1, let range = span, NSMaxRange(range) < token.range.location { finishWord() }
            span = span.map { NSUnionRange($0, token.range) } ?? token.range
            if token.word == "(" { depth += 1 }
            if token.word == ")" { depth -= 1 }
        }
        return done ? result : [:]
    }

    // CHANGE and MODIFY replace the entire definition. Refuse unfamiliar attributes
    // instead of reconstructing a lossy definition from information_schema.columns.
    private struct MySQLAttributes {
        var type = ""
        var charset = ""
        var defaultValue: String?
        var onUpdate = ""
        var comment = ""

        init(_ field: Field, _ definitions: [String: [String]]) throws {
            let unsupported = DBError("无法完整保留字段「\(field.name)」的属性，请在 SQL 编辑器中修改。")
            guard !field.generated,
                  let words = definitions[DBKind.mysql.id(field.name)] ?? definitions[DBKind.postgres.id(field.name)] ?? definitions[field.name],
                  !words.isEmpty else { throw unsupported }
            var items = words[...]
            func next() throws -> String {
                guard let word = items.popFirst() else { throw unsupported }
                return word
            }
            type = try next()
            while let attribute = items.popFirst() {
                switch attribute.uppercased() {
                case "UNSIGNED", "SIGNED", "ZEROFILL", "PRECISION": type += " " + attribute
                case "CHARACTER":
                    guard try next().uppercased() == "SET" else { throw unsupported }
                    charset += " CHARACTER SET " + (try next())
                case "COLLATE": charset += " COLLATE " + (try next())
                case "NOT":
                    guard try next().uppercased() == "NULL" else { throw unsupported }
                case "NULL", "AUTO_INCREMENT": break
                case "DEFAULT": defaultValue = try next()
                case "ON":
                    guard try next().uppercased() == "UPDATE" else { throw unsupported }
                    onUpdate = " ON UPDATE " + (try next())
                case "COMMENT": comment = " COMMENT " + (try next())
                default: throw unsupported
                }
            }
            let extra = field.extra.lowercased()
            guard !extra.contains("invisible"), !extra.contains("on update") || !onUpdate.isEmpty,
                  field.comment.isEmpty || !comment.isEmpty,
                  field.defaultValue == nil || defaultValue != nil else { throw unsupported }
        }
    }

    private static func mysqlDefinition(_ column: DesignColumn, definitions: [String: [String]]) throws -> String {
        let field = column.original
        let attrs = try field.map { try MySQLAttributes($0, definitions) }
        let type = try (column.type == field?.type ? attrs?.type : nil) ?? checkedType(column.type)
        let required = !column.nullable || column.pk || column.autoIncrement
        if let attrs, !attrs.charset.isEmpty, type != attrs.type {
            let base = type.split { $0.isWhitespace || $0 == "(" }.first?.uppercased()
            guard ["CHAR", "VARCHAR", "TINYTEXT", "TEXT", "MEDIUMTEXT", "LONGTEXT", "ENUM", "SET"].contains(base) else {
                throw DBError("字段「\(column.name)」的原字符集或排序规则无法应用于新类型，请在 SQL 编辑器中确认转换。")
            }
        }
        var definition = DBKind.mysql.id(column.name) + " " + type + (attrs?.charset ?? "")
        definition += required ? " NOT NULL" : " NULL"
        if column.defaultValue == field?.defaultValue {
            if let value = attrs?.defaultValue, !(required && value.uppercased() == "NULL") {
                definition += " DEFAULT " + value
            }
        } else if let value = column.defaultValue {
            definition += " DEFAULT " + (try mysqlDefault(value, type: type))
        }
        definition += attrs?.onUpdate ?? ""
        if column.autoIncrement { definition += " AUTO_INCREMENT" }
        if column.comment == field?.comment {
            definition += attrs?.comment ?? ""
        } else if !column.comment.isEmpty {
            definition += " COMMENT " + (try mysqlText(column.comment))
        }
        return definition
    }

    private static func mysql(table: Relation, original: [Field], columns: [DesignColumn], dropped: [Field],
                              ddl: String, comment: String) throws -> String {
        let kind = DBKind.mysql
        let keys = columns.filter(\.pk)
        let originalKeys = original.filter(\.pk).map(\.name)
        let replaceKey = keys.count != originalKeys.count || keys.compactMap { $0.original?.name } != originalKeys
        lazy var definitions = self.definitions(ddl)
        if replaceKey && !originalKeys.isEmpty && !keys.isEmpty {
            // The checkbox model only represents a plain primary key in field order.
            // Do not lose a prefix, sort direction, index options or a custom column order.
            let plain = [originalKeys.map(kind.id), originalKeys.map(DBKind.postgres.id), originalKeys]
            guard let primary = definitions["PRIMARY"], primary.count == 2, primary[0] == "KEY",
                  plain.contains(where: { names in
                      [",", ", "].contains { primary[1] == "(" + names.joined(separator: $0) + ")" }
                  }) else {
                throw DBError("原主键有特殊选项或自定义字段顺序，请在 SQL 编辑器中修改主键。")
            }
        }
        let autos = columns.filter(\.autoIncrement)
        guard autos.count <= 1 else { throw DBError("一个表只能设置一个自增字段。") }
        if let auto = autos.first {
            let alreadyAuto = DesignColumn(auto.original).autoIncrement
            if !alreadyAuto || auto.definitionChanged || replaceKey {
                guard matches(auto.type, #"(?i)(?:tinyint|smallint|mediumint|int|integer|bigint)(?:\([0-9]+\))?(?: +unsigned)?(?: +zerofill)?"#),
                      auto.defaultValue == nil else { throw DBError("自增字段需要使用整数类型并清空默认值。") }
                if (!alreadyAuto || auto.original?.pk == true) && auto.name != keys.first?.name {
                    throw DBError("请将自增字段设为主键的第一列，或在 SQL 编辑器中为它单独创建索引。")
                }
            }
        }
        var clauses = [String]()
        if replaceKey && !originalKeys.isEmpty { clauses.append("DROP PRIMARY KEY") }
        for field in dropped { clauses.append("DROP COLUMN " + kind.id(field.name)) }
        for (index, column) in columns.enumerated() {
            if let field = column.original {
                let renamed = field.name != column.name
                guard renamed || column.definitionChanged || column.comment != field.comment else { continue }
                let clause = renamed ? "CHANGE COLUMN " + kind.id(field.name) + " " : "MODIFY COLUMN "
                clauses.append(clause + (try mysqlDefinition(column, definitions: definitions)))
            } else {
                let position = index == 0 ? " FIRST" : " AFTER " + kind.id(columns[index - 1].name)
                clauses.append("ADD COLUMN " + (try mysqlDefinition(column, definitions: [:])) + position)
            }
        }
        if replaceKey && !keys.isEmpty {
            clauses.append("ADD PRIMARY KEY (" + keys.map { kind.id($0.name) }.joined(separator: ", ") + ")")
        }
        if table.comment != comment { clauses.append("COMMENT = " + (try mysqlText(comment))) }
        guard !clauses.isEmpty else { return "" }
        return "ALTER TABLE " + table.ref(kind) + "\n  " + clauses.joined(separator: ",\n  ") + ";"
    }
}
