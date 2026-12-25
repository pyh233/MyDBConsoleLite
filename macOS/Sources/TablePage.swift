import AppKit
import SQLite3

// Rebuild the predicate from known fields and SQL literals. More complex SQL belongs
// in a query tab, not in a SELECT fragment concatenated with the paging clauses.
enum TableSQL {
    static func predicate(_ raw: String, fields: [Field], kind: DBKind) throws -> String {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return "" }
        let invalid = DBError("请输入单个 WHERE 条件，例如 id >= 10 AND name LIKE 'A%'。复杂查询请使用 SQL 标签页。")
        guard !text.utf8.contains(0) else { throw invalid }
        let words = Set("AND OR NOT IS NULL TRUE FALSE LIKE ILIKE IN BETWEEN ESCAPE GLOB REGEXP".split(separator: " ").map(String.init))
        let functions = Set("LOWER UPPER TRIM LENGTH CHAR_LENGTH COALESCE DATE YEAR MONTH DAY ABS ROUND".split(separator: " ").map(String.init))
        let token = try NSRegularExpression(pattern: #"[A-Za-z_\p{L}][A-Za-z_0-9\p{L}]*|[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|'(?:''|[^'])*'|"(?:""|[^"])*"|`(?:``|[^`])*`|<=|>=|<>|!=|[=<>+*/%,()-]|\s+"#)
        let source = text as NSString
        var i = 0, depth = 0
        var parts = [String]()
        while i < source.length {
            guard let m = token.firstMatch(in: text, options: .anchored, range: NSRange(location: i, length: source.length - i)) else { throw invalid }
            let t = source.substring(with: m.range)
            i = NSMaxRange(m.range)
            let first = t.first!
            if first.isWhitespace { continue }
            let upper = t.uppercased()
            if i == m.range.length && upper == "WHERE" { continue }
            if first == "(" { depth += 1 }
            if first == ")" { depth -= 1; if depth < 0 { throw invalid } }
            if first == "'" {
                parts.append(kind.literal(String(t.dropFirst().dropLast()).replacingOccurrences(of: "''", with: "'")))
            } else if first.isLetter || first == "_" || first == "\"" || first == "`" {
                let quoted = first == "\"" || first == "`"
                let key = quoted ? String(t.dropFirst().dropLast()).replacingOccurrences(of: String(repeating: first, count: 2), with: String(first)) : t
                let function = !quoted && functions.contains(upper) && i < source.length &&
                    source.range(of: #"^\s*\("#, options: [.regularExpression, .anchored], range: NSRange(location: i, length: source.length - i)).location != NSNotFound
                if !quoted && (words.contains(upper) || function) { parts.append(upper) }
                else if let f = fields.first(where: { $0.name == key }) ?? fields.first(where: { $0.name.caseInsensitiveCompare(key) == .orderedSame }) {
                    parts.append(kind.id(f.name))
                } else { throw DBError("无法识别筛选字段或表达式「\(key)」。请检查列名，字符串请用单引号。") }
            } else { parts.append(t) }
        }
        guard !parts.isEmpty && depth == 0 else { throw invalid }
        return " WHERE (" + parts.joined(separator: " ") + ")"
    }

    static func cellFilter(_ field: Field, value: String?, excluding: Bool, sqliteType: Int32? = nil) -> String? {
        // This is editor input, not a SQL fragment. predicate() validates it and quotes
        // the resulting names and values for the actual destination dialect.
        let name = DBKind.sqlite.id(field.name)
        guard !name.contains("\0"), !name.contains(where: \.isNewline) else { return nil }
        guard let value else { return name + (excluding ? " IS NOT NULL" : " IS NULL") }
        guard !field.binary, sqliteType != SQLITE_BLOB, value.utf8.count <= 4096, !value.contains("\0"),
              !value.contains(where: \.isNewline), !value.contains("\u{FFFD}"), !value.hasSuffix(" bytes⟩") else { return nil }
        let numeric = ["INT","BIGINT","INTEGER","SMALLINT","TINYINT","MEDIUMINT","INT2","INT4","INT8"].contains(
            String(field.type.uppercased().prefix(while: { $0.isLetter || $0.isNumber })))
        let operand: String
        if sqliteType == SQLITE_FLOAT {
            guard let decimal = Double(value), decimal.isFinite else { return nil }
            operand = String(decimal)
        } else if (sqliteType == SQLITE_INTEGER || (sqliteType == nil && numeric)) &&
                    (Int64(value) != nil || UInt64(value) != nil) {
            operand = value
        } else {
            operand = DBKind.sqlite.literal(value)
        }
        return excluding ? "(\(name) <> \(operand) OR \(name) IS NULL)" : name + " = " + operand
    }

    static func verifyTarget(_ db: SQLConnection, _ kind: DBKind, _ table: Relation) throws {
        let name = kind.literal(table.name)
        let sql: String
        switch kind {
        case .mysql, .postgres:
            sql = "SELECT table_type FROM information_schema.tables WHERE table_schema=" +
                kind.literal(table.schema) + " AND table_name=" + name
        case .sqlite:
            sql = "SELECT type FROM main.sqlite_schema WHERE type IN ('table','view') AND name=" + name
        case .sqlServer:
            sql = "SELECT type_desc FROM sys.objects WHERE type IN ('U','V') AND object_id=OBJECT_ID(" +
                kind.literal(table.ref(kind)) + ")"
        }
        let metadata = try db.run(sql, limit: 2)
        guard metadata.rows.count == 1, let type = metadata.rows[0].first ?? nil,
              type.uppercased().contains("VIEW") == table.view else {
            throw DBError("对象已不存在或类型已变化，请刷新连接树并重新打开。")
        }
    }

    static func select(_ table: Relation, _ k: DBKind, _ fields: [Field], filter: String,
                       sort: String?, ascending: Bool, limit: Int, offset: Int) throws -> String {
        guard !fields.isEmpty else { throw DBError("未读取到字段，请检查表结构和访问权限。") }
        let names = fields.map(\.name)
        var sql = "SELECT " + names.map(k.id).joined(separator: ", ") + " FROM " + table.ref(k)
        sql += try predicate(filter, fields: fields, kind: k)
        var order = [String]()
        if let sort, names.contains(sort) { order.append(k.id(sort) + (ascending ? " ASC" : " DESC")) }
        order += fields.filter { $0.pk && $0.name != sort }.map { k.id($0.name) }
        if !order.isEmpty { sql += " ORDER BY " + order.joined(separator: ", ") }
        if k == .sqlServer {
            if order.isEmpty { sql += " ORDER BY (SELECT NULL)" }
            return sql + " OFFSET \(offset) ROWS FETCH NEXT \(limit) ROWS ONLY"
        }
        return sql + " LIMIT \(limit) OFFSET \(offset)"
    }

    static func key(_ k: DBKind, _ fields: [Field], _ r: QueryResult, _ row: Int) -> [String]? {
        guard !r.truncated, r.rows.indices.contains(row), r.columns == fields.map(\.name), r.rows[row].count == fields.count else { return nil }
        var values = [String]()
        for (index, f) in fields.enumerated() where f.pk {
            guard !f.binary, let value = r.rows[row][index], !value.contains("\u{FFFD}"),
                  !value.hasSuffix(" bytes⟩") else { return nil }
            if k == .sqlite {
                guard r.sqliteTypes.indices.contains(row), r.sqliteTypes[row].indices.contains(index) else { return nil }
                switch Int32(r.sqliteTypes[row][index]) {
                case SQLITE_INTEGER:
                    guard let integer = Int64(value) else { return nil }
                    values.append(String(integer))
                case SQLITE_TEXT: values.append(k.literal(value))
                default: return nil
                }
                continue
            }
            // Avoid floating-point conversion of a quoted 64-bit integer by MySQL.
            let intType = f.type.lowercased().split { !$0.isLetter }.first ?? ""
            if k == .mysql && ["int","bigint","tinyint","mediumint","smallint","integer"].contains(intType),
               let n = Int64(value).map(String.init) ?? UInt64(value).map(String.init) {
                values.append(n)
            } else { values.append(k.literal(value)) }
        }
        return values.isEmpty ? nil : values
    }

    // Only re-read the selected keys on a write, never on a normal page load.
    // Re-read rows may arrive in a different order from the sorted grid.
    static func write(_ db: SQLConnection, _ kind: DBKind, _ table: Relation, fields: [Field],
                      snapshot: QueryResult, selection: IndexSet, command: String) throws -> Int {
        func apply() throws -> Int {
            try verifyTarget(db, kind, table)
            guard try Catalog.fields(db, kind, table) == fields else {
                throw DBError("表结构已变更，请刷新后重试。")
            }
            if command.hasPrefix("INSERT INTO "), selection.isEmpty {
                return try db.run(command, limit: 1).affected
            }
            let stale = DBError("选中的记录已变化或无法唯一定位，请先刷新再操作。")
            guard let predicate = whereKeys(kind, fields, snapshot, selection) else { throw stale }
            let columns = fields.map { kind.id($0.name) }.joined(separator: ", ")
            let query = "SELECT " + columns + " FROM " + table.ref(kind) + predicate
            let current = try db.run(query, limit: selection.count)
            guard !current.truncated, current.rows.count == selection.count else { throw stale }
            var positions = [[String]: Int]()
            for i in selection {
                guard let pk = key(kind, fields, snapshot, i),
                      positions.updateValue(i, forKey: pk) == nil else { throw stale }
            }
            for i in current.rows.indices {
                guard let pk = key(kind, fields, current, i), let previous = positions.removeValue(forKey: pk),
                      kind != .sqlite || current.sqliteTypes[i] == snapshot.sqliteTypes[previous] else { throw stale }
                for (old, new) in zip(snapshot.rows[previous], current.rows[i]) {
                    switch (old, new) {
                    case (nil, nil): break
                    case let (a?, b?) where a.utf8.elementsEqual(b.utf8): break
                    default: throw stale
                    }
                }
            }
            let affected = try db.run(command + predicate, limit: 1).affected
            if kind == .sqlite && affected != selection.count { throw stale }
            return affected
        }
        if let sqlite = db as? SQLiteConnection { return try sqlite.withGridSavepoint(apply) }
        return try apply()
    }

    static func whereKeys(_ k: DBKind, _ fields: [Field], _ r: QueryResult, _ rows: IndexSet) -> String? {
        let names = fields.filter(\.pk).map { k.id($0.name) }
        guard !rows.isEmpty && !names.isEmpty else { return nil }
        func tuple(_ values: [String]) -> String {
            values.count == 1 ? values[0] : "(" + values.joined(separator: ", ") + ")"
        }
        var keys = [String]()
        for index in rows {
            guard let values = key(k, fields, r, index) else { return nil }
            keys.append(tuple(values))
        }
        return " WHERE " + tuple(names) + " IN (" + keys.joined(separator: ", ") + ")"
    }
}

private final class TableSurface: NSView {
    private var ddlScroll: NSScrollView?
    func displayDDL(_ sql: String?) {
        if let scroll = ddlScroll { scroll.removeFromSuperview(); ddlScroll = nil }
        guard let sql else { return }
        let viewer = NSScrollView()
        let ddl = NSTextView()
        viewer.hasVerticalScroller = true
        viewer.autohidesScrollers = true
        ddl.isEditable = false
        ddl.isRichText = false
        ddl.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        ddl.textColor = Ink.dark
        ddl.textContainerInset = NSSize(width: 15, height: 15)
        ddl.autoresizingMask = .width
        ddl.textContainer?.widthTracksTextView = true
        viewer.documentView = ddl
        content.fill(viewer)
        ddlScroll = viewer
        ddl.string = sql.isEmpty ? "未读取到 DDL" : sql
        highlightSQL(ddl)
        ddl.scrollToBeginningOfDocument(nil)
    }
    let content = NSView().flex(.vertical)
    let insert = button("新增", "plus.circle", Ink.green) {}
    let duplicate = button("复制行", "plus.square.on.square", Ink.blue) {}
    let remove = button("删除", "trash", .systemRed) {}
    let first = button("", "backward.end", tip: "第一页") {}
    let back = button("", "chevron.left", tip: "上一页") {}
    let next = button("", "chevron.right", tip: "下一页") {}
    let page = textLabel("", 12, Ink.dark, .medium)
    let access = textLabel("", 12, Ink.sub)
    let tools = NSView()
    let paging = NSView()
    let filters = NSView()
    let copyDDL = button("复制 DDL", "doc.on.doc", Ink.blue) {}
    let openSQL = button("SQL", "chevron.left.forwardslash.chevron.right", Ink.blue, tip:"在查询标签页打开 SQL") {}
    var sql = ""
    var displayedMode = 0
    var more = false
}

extension Page {
    private var surface: TableSurface? { view.subviews.first as? TableSurface }
    private var kind: DBKind { session.profile.kind }
    private var pageSize: Int { Int(sizePicker.titleOfSelectedItem ?? "") ?? 100 }

    // An offscreen NSTableView isn't the only large object: AppKit also keeps
    // backing stores for its toolbars. Keep the grid model, controls with user
    // input and pagination state. Rebuilding the chrome never contacts the DB.
    func parkTable() {
        guard let bar = surface, job == nil, view.window == nil, bar.displayedMode == 0 else { return }
        parkedTable = (bar.sql, bar.more)
        bar.removeFromSuperview()
    }

    func restoreTable() {
        guard let state = parkedTable, let table else { return }
        makeTable(table)
        parkedTable = nil
        surface?.more = state.more
        surface?.sql = state.sql
        updateActions()
    }

    func makeTable(_ relation: Relation) {
        table = relation
        let bar = TableSurface()
        if parkedTable == nil {
            sizePicker.width(76)
            progress.width(16).height(16)
        }
        view.fill(bar)
        mode.selectedSegment = 0
        mode.target = self
        mode.action = #selector(switchMode)
        mode.segmentStyle = .rounded
        for i in 0..<mode.segmentCount { mode.setWidth(50, forSegment: i) }
        filter.target = self
        filter.action = #selector(applyFilter)
        filter.bezelStyle = .roundedBezel
        filter.toolTip = "例如 id >= 10 AND name LIKE 'A%'"
        sizePicker.target = self
        sizePicker.action = #selector(applyFilter)
        bar.insert.handler = { [weak self] in MainActor.assumeIsolated { self?.addRecord(false) } }
        bar.duplicate.handler = { [weak self] in MainActor.assumeIsolated { self?.addRecord(true) } }
        bar.remove.handler = { [weak self] in self?.deleteRecords() }
        bar.first.handler = { [weak self] in self?.movePage(0) }
        bar.back.handler = { [weak self] in if let self { self.movePage(self.pageNumber - 1) } }
        bar.next.handler = { [weak self] in if let self { self.movePage(self.pageNumber + 1) } }
        bar.copyDDL.handler = { [weak self] in
            guard let self, let sql = self.surface?.sql else { return }
            clipboard(sql)
            self.setNote("已复制 DDL")
        }
        bar.openSQL.handler = { [weak self] in
            guard let self, let sql = self.surface?.sql, !sql.isEmpty else { return }
            _ = self.app.launch(self.session, self.schema, sql: sql, title: self.name + " · SQL")
        }
        let export = button("导出", "square.and.arrow.up", Ink.blue, tip:"导出当前页") { [weak self] in self?.app.export() }
        let reload = button("", "arrow.clockwise", Ink.blue, tip:"刷新  ⌘R") { [weak self] in self?.refresh() }
        let design = button("", "square.and.pencil", Ink.blue, tip:"设计表格") { [weak self] in
            guard let self else { return }
            self.app.designTable(self.session,relation)
        }
        design.isHidden = relation.view
        bar.tools.fill(row([separator(), bar.insert, bar.duplicate, bar.remove], 5))
        stopButton.handler = { [weak self] in self?.stop() }
        stopButton.isEnabled = false
        progress.style = .spinning
        progress.controlSize = .small
        progress.isDisplayedWhenStopped = false
        let actions = row([mode, design, bar.tools, space(), bar.copyDDL, bar.openSQL, export, separator(), reload, stopButton], 7, 12)
        let top = toolbarScroller(actions, height: 42, minWidth: 680,
            buttons:[bar.insert,bar.duplicate,bar.remove,bar.copyDDL,bar.openSQL,export]) { [weak mode, weak actions] small in
            actions?.spacing = small ? 2 : 6
            actions?.edgeInsets = NSEdgeInsets(top:0,left:small ? 7 : 11,bottom:0,right:small ? 7 : 11)
            for i in 0..<4 { mode?.setWidth(small ? 41 : 50, forSegment:i) }
        }
        let apply = button("筛选", "line.3.horizontal.decrease.circle", Ink.blue) { [weak self] in self?.applyFilter() }
        let reset = button("清除") { [weak self] in
            guard let self, self.job == nil else { return }
            self.filter.stringValue = ""
            self.applyFilter()
        }
        let find = button("", "magnifyingglass", tip: "查找当前页  ⌘F") { [weak self] in self?.grid.find() }
        bar.filters.fill(column([row([filter, apply, reset, separator(), find], 6, 12).height(32), NSView().height(7)]))
        bar.paging.fill(row([bar.first, bar.back, bar.page, bar.next, separator(14),
                            textLabel("每页", 12, Ink.sub), sizePicker], 5))
        bar.access.flex()
        let footer = row([bar.paging, countLabel, progress, space(), bar.access], 8, 11).height(35).bg(Ink.gray)
        let content = bar.content
        content.fill(grid.flex(.vertical))
        bar.fill(column([top, bar.filters, line(), content, line(), footer]))
        grid.onSelectionChange = { [weak self] in self?.updateActions() }
        grid.onFilter = { [weak self] menu, row, col in
            guard let self, self.job == nil, self.mode.selectedSegment == 0, !self.result.truncated,
                  self.fields.indices.contains(col), self.result.rows.indices.contains(row),
                  self.result.rows[row].indices.contains(col) else { return }
            let field = self.fields[col], value = self.result.rows[row][col], original = self.session
            for exclude in [false, true] {
                guard let condition = TableSQL.cellFilter(field, value: value, excluding: exclude,
                                                           sqliteType: self.result.sqliteType(row, col)) else { continue }
                let label = exclude ? "追加排除条件" : "追加匹配条件"
                menu.option(label + " · " + field.name, "line.3.horizontal.decrease.circle") { [weak self] in
                    guard let self, self.mode.selectedSegment == 0, self.job == nil, self.session === original,
                          self.fields.indices.contains(col), self.fields[col] == field,
                          self.result.rows.indices.contains(row), self.result.rows[row].indices.contains(col),
                          self.result.rows[row][col] == value else { return }
                    let previous = self.filter.stringValue.trimmingCharacters(in:.whitespacesAndNewlines)
                        .replacingOccurrences(of: #"(?i)^WHERE\s+"#, with: "", options:.regularExpression)
                    self.filter.stringValue = previous.isEmpty ? condition : "(\(previous)) AND " + condition
                    self.view.window?.makeFirstResponder(self.filter)
                    self.setNote("已追加 WHERE 条件，按回车后向数据库查询。")
                }
            }
        }
        grid.onSort = { [weak self] field in
            guard let self, self.job == nil, self.mode.selectedSegment == 0 else { return }
            self.ascending = field == self.sortColumn ? !self.ascending : true
            self.sortColumn = field
            self.movePage(0)
        }
        updateActions()
    }

    @objc private func switchMode() {
        guard job == nil else { mode.selectedSegment = surface?.displayedMode ?? 0; return }
        loadTable()
    }

    @objc private func applyFilter() { movePage(0) }

    private func movePage(_ index: Int) {
        guard job == nil else { return }
        pageNumber = max(0, index)
        loadTable()
    }

    private var writableTable: Bool {
        kind != .sqlServer && mode.selectedSegment == 0 && table?.view == false && !session.profile.readOnly && !fields.isEmpty
    }

    private func updateActions() {
        guard let b = surface else { return }
        let data = mode.selectedSegment == 0
        let ddl = mode.selectedSegment == 3
        let selected = grid.selectedRows
        b.tools.isHidden = !data || kind == .sqlServer
        b.paging.isHidden = !data
        b.filters.isHidden = !data
        grid.isHidden = ddl
        b.copyDDL.isHidden = !ddl
        b.copyDDL.isEnabled = !b.sql.isEmpty
        b.openSQL.isEnabled = !b.sql.isEmpty
        b.insert.isEnabled = writableTable
        b.duplicate.isEnabled = writableTable && !result.truncated && selected.count == 1
        b.remove.isEnabled = writableTable && !selected.isEmpty && selected.allSatisfy { TableSQL.key(kind, fields, result, $0) != nil }
        b.first.isEnabled = pageNumber > 0
        b.back.isEnabled = pageNumber > 0
        b.next.isEnabled = b.more
        b.page.stringValue = "第 \(pageNumber + 1) 页"
        let pk = fields.filter(\.pk)
        if !data { b.access.stringValue = "" }
        else if !writableTable { b.access.stringValue = table?.view == true ? "视图 · 只读" : "只读" }
        else if result.truncated { b.access.stringValue = "数据不完整，已禁用修改和删除" }
        else if pk.isEmpty || pk.contains(where: \.binary) { b.access.stringValue = "无可用主键 · 仅可新增" }
        else { b.access.stringValue = selected.isEmpty ? "双击单元格编辑" : "已选择 \(selected.count) 行" }
        b.access.toolTip = b.access.stringValue
    }

    func resetTable(_ notice: String) {
        awaitingRefresh = true
        mode.selectedSegment = 0
        surface?.displayedMode = 0
        surface?.displayDDL(nil)
        fields.removeAll()
        grid.onEdit = nil
        grid.rowOffset = 0
        result = QueryResult(message: notice)
        grid.display(result)
        if parkedTable != nil { parkedTable = ("",false) }
        surface?.more = false
        surface?.sql = ""
        countLabel.stringValue = "待刷新"
        updateActions()
        setNote(notice)
    }

    func releaseTableRows() -> Int {
        guard (surface?.displayedMode == 0 || parkedTable != nil), job == nil, !dirty, view.window == nil,
              !result.rows.isEmpty else { return 0 }
        let bytes = result.estimatedBytes
        resetTable("已释放后台表数据，按 ⌘R 刷新当前页。")
        return bytes
    }

    func loadTable() {
        guard let relation = table, let b = surface else { return }
        guard job == nil else { mode.selectedSegment = b.displayedMode; return }
        let verify = awaitingRefresh
        let section = mode.selectedSegment, k = kind, s = session
        let size = pageSize, offset = pageNumber * size
        let condition = filter.stringValue, sort = sortColumn, asc = ascending

        let sameSection = b.displayedMode == section
        b.displayedMode = section
        b.sql = ""
        b.more = false
        b.displayDDL(nil)
        fields.removeAll()
        result = QueryResult()
        grid.onEdit = nil
        if sameSection { grid.clearRows() } else { grid.display(QueryResult()) }
        countLabel.stringValue = ""
        updateActions()

        work({ db -> ([Field], QueryResult, String) in
            if verify { try TableSQL.verifyTarget(db,k,relation) }
            let fields = section <= 1 ? try Catalog.fields(db, k, relation) : []
            try s.ensureRunning()
            switch section {
            case 1:
                var labels = ["字段名", "类型", "主键", "允许空值", "默认值", "其他属性", "注释"]
                if k == .mysql { labels.append("字符集") }
                if k == .mysql || k == .sqlServer { labels.append("排序规则") }
                let rows = fields.map { f -> [String?] in
                    var cells: [String?] = [f.name, f.type, f.pk ? "是" : "", f.nullable ? "是" : "否", f.defaultValue, f.extra, f.comment]
                    if k == .mysql { cells.append(f.charset) }
                    if k == .mysql || k == .sqlServer { cells.append(f.collation) }
                    return cells
                }
                return (fields, QueryResult(columns: labels, rows: rows), "")
            case 2:
                return (fields, try Catalog.indexes(db, k, relation), "")
            case 3:
                let ddl = try Catalog.ddl(db, k, relation)
                return (fields, QueryResult(columns: ["DDL"], rows: [[ddl]]), ddl)
            default:
                let sql = try TableSQL.select(relation, k, fields, filter: condition, sort: sort, ascending: asc,
                                              limit: size + 1, offset: offset)
                let data = try db.run(sql, limit: size + 1)
                let displaySQL = try TableSQL.select(relation, k, fields, filter: condition, sort: sort, ascending: asc,
                                                     limit: size, offset: offset)
                return (fields, data, displaySQL)
            }
        }) { [weak self] info in
            guard let self, let b = self.surface else { return }
            let (fields, data, sql) = info
            self.awaitingRefresh = false
            self.fields = fields
            self.result = data
            b.sql = sql
            b.more = section == 0 && data.rows.count > size
            if b.more {
                self.result.rows.removeLast()
                if !self.result.sqliteTypes.isEmpty { self.result.sqliteTypes.removeLast() }
            }
            let count = self.result.rows.count
            self.grid.rowOffset = section == 0 ? offset : 0
            if section == 0 {
                self.grid.display(self.result, types: fields.map(\.type), comments: fields.map(\.comment),
                                  primaryKeys: Set(fields.filter(\.pk).map(\.name)), sortColumn: sort, ascending: asc)
                if self.writableTable && !data.truncated && fields.contains(where: \.pk) && !fields.contains(where: { $0.pk && $0.binary }) {
                    self.grid.onEdit = { [weak self] row, column in MainActor.assumeIsolated { self?.editRecord(row, column) } }
                }
                self.countLabel.stringValue = count == 0 ? "0 条记录" : "第 \(offset + 1) – \(offset + count) 条记录"
            } else if section == 3 {
                b.displayDDL(sql)
                self.countLabel.stringValue = relation.view ? "视图定义" : "表定义"
            } else {
                self.grid.display(data, rowToolTips: section == 1 ? fields.map(\.comment) : [])
                self.countLabel.stringValue = section == 1 ? "\(count) 个字段" : "\(count) 条索引信息"
            }
            self.updateActions()
            let detail = data.message.isEmpty ? "" : "    ·    " + data.message
            self.setNote("\(relation.schema).\(relation.name)    ·    " + self.countLabel.stringValue + "    ·    " + self.lastDuration + detail)
            self.app.trimTableCache()
        }
    }

    @MainActor private func editRecord(_ row: Int, _ column: Int) {
        guard job == nil, writableTable, let table, fields.indices.contains(column),
              TableSQL.key(kind, fields, result, row) != nil else {
            warn("需要完整的主键值才能修改记录。")
            return
        }
        guard fields[column].binary || result.sqliteType(row, column) != SQLITE_BLOB else {
            warn("该单元格实际存储的是二进制数据，请在 SQL 编辑器中修改。")
            return
        }
        let field = fields[column], old = result.rows[row][column], original = session, snapshot = result
        RecordDialog.edit(field, value: old) { [weak self] value in
            guard let self, self.session === original, old != value else { return }
            if field.pk && !ask("修改主键？", "表「\(table.name)」的主键字段「\(field.name)」将被修改。", accept: "修改", destructive: true) { return }
            let k = self.kind
            self.writeRecord("UPDATE " + table.ref(k) + " SET " + k.id(field.name) + " = " + k.literal(value),
                             snapshot: snapshot, selection: IndexSet(integer: row))
        }
    }

    @MainActor private func addRecord(_ copying: Bool) {
        guard job == nil, writableTable, let table else { return }
        var original: [String?]?
        if copying {
            guard !result.truncated, grid.selectedRows.count == 1, let index = grid.selectedRows.first,
                  result.rows.indices.contains(index), result.columns == fields.map(\.name) else { return }
            guard !fields.indices.contains(where: { !fields[$0].binary && result.sqliteType(index, $0) == SQLITE_BLOB }) else {
                warn("记录包含动态存储的二进制数据，请在 SQL 编辑器中复制。")
                return
            }
            original = result.rows[index]
        }
        let target = session
        RecordDialog.insert(fields, copy: original) { [weak self] values in
            guard let self, self.session === target else { return }
            let k = self.kind
            let keys = self.fields.map(\.name).filter { values.keys.contains($0) }
            var sql = "INSERT INTO " + table.ref(k)
            if keys.isEmpty {
                sql += k == .mysql ? " () VALUES ()" : " DEFAULT VALUES"
            } else {
                sql += " (" + keys.map(k.id).joined(separator: ", ") + ") VALUES ("
                sql += keys.map { k.literal(values[$0] ?? nil) }.joined(separator: ", ") + ")"
            }
            self.writeRecord(sql)
        }
    }

    private func deleteRecords() {
        let selected = grid.selectedRows
        guard job == nil, writableTable, let table, !selected.isEmpty,
              selected.allSatisfy({ TableSQL.key(kind, fields, result, $0) != nil }) else { return }
        let snapshot = result
        guard ask("删除选中的 \(selected.count) 条记录？",
                  "\(session.profile.location(table.schema)) / \(table.name)\n将按主键删除，操作可能无法撤销。",
                  accept: "删除", destructive: true) else { return }
        writeRecord("DELETE FROM " + table.ref(kind), snapshot: snapshot, selection: selected,
                    previous: selected.count == result.rows.count && !((surface?.more) ?? false))
    }

    private func writeRecord(_ sql: String, snapshot: QueryResult = QueryResult(), selection: IndexSet = [], previous: Bool = false) {
        guard job == nil, writableTable, let table else { return }
        if session.profile.environment == "正式", !sql.hasPrefix("DELETE "),
           !ask("确认写入正式环境？", session.profile.location(table.schema) + " / " + table.name, accept: "确认写入", destructive: true) { return }
        let k = kind, expected = fields
        work({ db -> Int in
            try TableSQL.write(db, k, table, fields: expected, snapshot: snapshot, selection: selection, command: sql)
        }) { [weak self] affected in
            guard let self else { return }
            if affected == 0 { warn("未修改任何记录，数据可能已发生变化。") }
            if previous && affected > 0 { self.pageNumber = max(0, self.pageNumber - 1) }
            self.loadTable()
        }
    }
}
