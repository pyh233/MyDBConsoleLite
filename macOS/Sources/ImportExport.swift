import AppKit
import UniformTypeIdentifiers

private enum ExportStyle: String {
    case spreadsheet = "CSV   ·   防止公式执行（推荐用于表格软件）"
    case raw = "CSV   ·   原始值（用于数据库交换）"
    case json = "JSON   ·   UTF-8"
    case inserts = "SQL   ·   INSERT 语句"

    var suffix: String {
        switch self {
        case .spreadsheet, .raw: return "csv"
        case .json: return "json"
        case .inserts: return "sql"
        }
    }

    func write(_ result: QueryResult, target: Relation?, kind: DBKind, generated: Set<String>, to url: URL) throws {
        let bytes: Data
        switch self {
        case .spreadsheet: bytes = Transfer.csv(result)
        case .raw: bytes = Transfer.csv(result, protectFormulas: false)
        case .json: return try Transfer.writeJSON(result, to: url)
        case .inserts:
            guard let target else { throw DBError("请从数据表导出 INSERT 语句。") }
            var source = result
            if !generated.isEmpty {
                let keep = result.columns.indices.filter { !generated.contains(result.columns[$0]) }
                source.columns = keep.map { result.columns[$0] }
                source.rows = result.rows.map { row in keep.map { row[$0] } }
                source.sqliteTypes = result.sqliteTypes.map { row in keep.map { row[$0] } }
            }
            let lines = try Transfer.inserts(source, table: target, kind: kind)
            bytes = Data((lines.joined(separator: "\n") + "\n").utf8)
        }
        try bytes.write(to: url, options: .atomic)
    }
}

private struct CSVInsert {
    let count: Int
    let names: [String]
    let statement: String

    static func prepare(_ file: URL, target: Relation, kind: DBKind, fields: [Field]) throws -> CSVInsert {
        let maxBytes = 4 * 1024 * 1024
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        guard let data = try handle.read(upToCount: maxBytes + 1), !data.isEmpty else { throw DBError("CSV 文件为空。") }
        guard data.count <= maxBytes else { throw DBError("单次导入上限为 4 MB，请将文件拆分后再试。") }
        // Bound the number of fields before allocating the parsed array. Doubled
        // quotes inside a quoted field toggle the state twice with no separator.
        var quoted = false, separators = 0
        for byte in data {
            if byte == 34 { quoted.toggle() }
            if !quoted && (byte == 44 || byte == 10 || byte == 13) {
                separators += 1
                if separators > 420_000 { throw DBError("CSV 中的分隔符过多，请将文件拆分后再试。") }
            }
        }
        let input = try Transfer.parseCSV(data)
        guard !input.rows.isEmpty else { throw DBError("CSV 只有表头，没有可导入的记录。") }
        guard input.rows.count <= 10_000, input.columns.count * input.rows.count <= 200_000 else {
            throw DBError("单次最多导入 10,000 行、200,000 个单元格，请将文件拆分后再试。")
        }
        let lookup = Dictionary(fields.map { ($0.name, $0) }, uniquingKeysWith: { first, _ in first })
        for name in input.columns {
            guard let field = lookup[name] else {
                throw DBError("表中找不到字段「\(String(name.prefix(100)))」。CSV 首行应与目标字段名一致，区分大小写。")
            }
            if field.generated { throw DBError("「\(name)」是自动计算的字段，请从 CSV 中移除此列。") }
            if field.binary { throw DBError("「\(name)」是二进制字段。CSV 仅支持导入文本值，请移除此列。") }
        }

        // One statement, without starting or closing any transaction already owned by the user.
        let columns = input.columns.map(kind.id).joined(separator: ", ")
        var sql = "INSERT INTO " + target.ref(kind) + " (" + columns + ") VALUES\n"
        for (index, record) in input.rows.enumerated() {
            if kind == .postgres && record.contains(where: { $0?.contains("\0") == true }) {
                throw DBError("第 \(index + 1) 条数据含有 PostgreSQL 文本不支持的空字符。")
            }
            if index > 0 { sql += ",\n" }
            sql += "(" + record.map(kind.literal).joined(separator: ", ") + ")"
        }
        return CSVInsert(count: input.rows.count, names: input.columns, statement: sql)
    }
}

extension Console {
    func export() {
        guard let page = current, !page.result.columns.isEmpty else {
            warn("请先打开数据表或运行查询，生成要导出的结果。", "没有可导出的数据")
            return
        }
        guard page.job == nil else { warn("请等待当前操作完成后再导出。"); return }
        let snapshot = page.result
        let kind = page.session.profile.kind
        let table = page.mode.selectedSegment == 0 ? page.table : nil
        let fields = table == nil ? [] : page.fields
        let binary = fields.contains { $0.binary }
        let generated = Set(fields.filter(\.generated).map(\.name))
        let includesPlaceholder = snapshot.rows.contains { row in
            row.contains { value in
                guard let value else { return false }
                return value.hasPrefix("⟨") && value.hasSuffix(" bytes⟩")
            }
        }
        var styles: [ExportStyle] = [.spreadsheet, .raw, .json]
        if kind != .sqlServer, let table, !table.view, !snapshot.truncated, !snapshot.rows.isEmpty, !binary, !includesPlaceholder,
           snapshot.columns.allSatisfy({ name in fields.contains { $0.name == name } }) {
            styles.append(.inserts)
        }

        var notes = ["仅导出当前结果中的 \(snapshot.rows.count) 行、\(snapshot.columns.count) 列，其他分页不包含在内。"]
        if snapshot.truncated { notes.append("当前结果已截断。") }
        if includesPlaceholder { notes.append("超大字段将保留显示的占位文字。") }
        if binary { notes.append("二进制字段仅导出显示的文本。") }
        if styles.contains(.inserts) && !generated.isEmpty { notes.append("SQL 将跳过自动计算的字段。") }
        notes.append("CSV 中的 NULL 写为未加引号的 \\N。推荐模式会在疑似公式前添加单引号。")
        let menu = popup(styles.map(\.rawValue))
        menu.frame = NSRect(x: 0, y: 0, width: 355, height: 26)
        menu.controlSize = .regular
        guard ask("导出当前结果", notes.joined(separator: "\n"), accept: "下一步", accessory: menu),
              styles.indices.contains(menu.indexOfSelectedItem) else { return }
        let style = styles[menu.indexOfSelectedItem]
        if style == .raw && Transfer.hasFormulaRisk(snapshot) &&
            !ask("导出未经防护的 CSV？", "结果中有可能被表格软件作为公式执行的值。请仅用于数据库交换，避免在表格软件中直接打开。",
                 accept: "导出原始值") { return }
        let file = NSSavePanel()
        file.title = "导出当前结果"
        file.prompt = "导出"
        file.message = "当前页 · \(snapshot.rows.count) 行 · UTF-8"
        if let type = UTType(filenameExtension: style.suffix) { file.allowedContentTypes = [type] }
        file.canCreateDirectories = true
        let name = String(page.name.prefix(90)).replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: ":", with: "_")
        file.nameFieldStringValue = name + "." + style.suffix
        guard file.runModal() == .OK, let url = file.url else { return }
        status.stringValue = "正在导出 \(snapshot.rows.count) 行…"
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            do {
                try style.write(snapshot, target: table, kind: kind, generated: generated, to: url)
                DispatchQueue.main.async { [weak self] in
                    self?.status.stringValue = "已导出 \(snapshot.rows.count) 行至 \(url.lastPathComponent)"
                }
            } catch {
                DispatchQueue.main.async { [weak self] in
                    self?.status.stringValue = "导出失败"
                    warn(error.localizedDescription, "无法导出文件")
                }
            }
        }
    }

    func importFile() {
        let menu = NSMenu()
        menu.option("打开 SQL 文件…", "doc.text") { [weak self] in self?.openSQL() }
        menu.option("将 CSV 追加到当前表…", "tablecells") { [weak self] in self?.importCSV() }
        menu.popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
    }

    private func importCSV() {
        guard let page = current, let target = page.table, !target.view, page.mode.selectedSegment == 0, !page.fields.isEmpty else {
            warn("请先打开目标表，切换到「数据」页并等待字段加载完成。", "请选择要导入的数据表")
            return
        }
        let original = page.session
        let profile = original.profile
        guard profile.kind != .sqlServer else { warn("SQL Server 暂不支持 CSV 写入，请使用 SQL 查询。"); return }
        guard !profile.readOnly else { warn("当前连接为只读模式，不能追加记录。"); return }
        guard page.job == nil else { warn("请等待当前操作完成后再导入。"); return }
        let file = NSOpenPanel()
        file.title = "向 \(target.name) 追加 CSV 记录"
        file.message = "选择 UTF-8 编码的 CSV 文件。首行须为字段名。每次最多 4 MB、10,000 行、200,000 个单元格。"
        file.prompt = "检查文件"
        file.allowedContentTypes = [.commaSeparatedText]
        file.allowsMultipleSelection = false
        guard file.runModal() == .OK, let url = file.url else { return }
        let fields = page.fields
        status.stringValue = "正在检查 \(url.lastPathComponent)…"
        DispatchQueue.global(qos: .userInitiated).async { [weak self, weak page] in
            let prepared = Result { try CSVInsert.prepare(url, target: target, kind: profile.kind, fields: fields) }
            DispatchQueue.main.async { [weak self, weak page] in
                guard let self, let page, self.current === page, page.table == target,
                      page.session === original, page.fields == fields, page.job == nil, page.mode.selectedSegment == 0 else { return }
                self.status.stringValue = "就绪"
                switch prepared {
                case .failure(let error):
                    warn(error.localizedDescription, "无法导入 CSV")
                case .success(let batch):
                    let summary = batch.names.prefix(10).map { String($0.prefix(28)) }.joined(separator: "、")
                        + (batch.names.count > 10 ? " 等 \(batch.names.count) 列" : "")
                    let info = """
                    连接  \(profile.displayName)
                    目标  \(target.schema).\(target.name)
                    文件  \(url.lastPathComponent)
                    字段  \(summary)

                    未加引号的 \\N 表示 NULL，空字段保留为空字符串。将执行一条 INSERT 语句，沿用当前连接的事务设置。
                    """
                    guard ask("向表中追加 \(batch.count) 行？", info, accept: "追加记录") else { return }
                    guard self.current === page, page.session === original, page.fields == fields,
                          page.mode.selectedSegment == 0, self.sessions[profile.id] === original else { return }
                    page.work({ db in
                        try TableSQL.verifyTarget(db,profile.kind,target)
                        guard try Catalog.fields(db,profile.kind,target) == fields else {
                            throw DBError("表结构已变更，请刷新并重新检查 CSV。")
                        }
                        try original.ensureRunning()
                        return try db.run(batch.statement, limit: 1)
                    }) { [weak self, weak page] result in
                        page?.refresh()
                        self?.status.stringValue = "已执行 CSV 导入，影响 \(result.affected) 行"
                    }
                }
            }
        }
    }
}
