import AppKit

private enum FieldPart: Int, CaseIterable {
    case name, type, length, scale, required, generated, key, comment, defaultValue, increment

    var title: String {
        ["名称", "类型", "长度", "小数点", "不是 Null", "虚拟", "键", "注释", "默认值", "自增"][rawValue]
    }
    var width: CGFloat { [148, 146, 61, 60, 75, 50, 46, 180, 207, 50][rawValue] }
    var toggle: Bool { self == .required || self == .generated || self == .key || self == .increment }
}

// Keep ENUM/SET literals and other non-numeric type expressions intact.
// For DECIMAL(10,2) UNSIGNED the modifier belongs after the precision.
private struct TypeParts {
    var name: String
    var length = ""
    var scale = ""

    init(_ type: String) {
        name = type
        guard let range = type.range(of: #"^[A-Za-z][A-Za-z0-9_ ]*\(\s*\d+\s*(?:,\s*\d+\s*)?\)"#, options: .regularExpression),
              let open = type[range].firstIndex(of: "(") else { return }
        let values = type[open..<range.upperBound].dropFirst().dropLast().split(separator: ",")
        length = values[0].trimmingCharacters(in: .whitespaces)
        if values.count == 2 { scale = values[1].trimmingCharacters(in: .whitespaces) }
        name = String(type[..<open]).trimmingCharacters(in: .whitespaces) + type[range.upperBound...]
    }

    var base: String { String(name.prefix { !$0.isWhitespace }).uppercased() }
    var integer: Bool { ["TINYINT", "SMALLINT", "MEDIUMINT", "INT", "INTEGER", "BIGINT"].contains(base) }
    var decimal: Bool { ["DEC", "DECIMAL", "NUMERIC", "REAL", "FLOAT", "DOUBLE"].contains(base) }
    var sized: Bool {
        !name.contains("(") && (integer || decimal || !length.isEmpty ||
            ["CHAR", "VARCHAR", "CHARACTER", "BINARY", "VARBINARY", "BIT", "TIME", "DATETIME", "TIMESTAMP"].contains(base))
    }
    var full: String {
        guard !length.isEmpty || !scale.isEmpty else { return name }
        let suffix = name.range(of: #"(?i)\s+(?:unsigned|signed|zerofill|with|without)\b"#, options: .regularExpression)
        let pos = suffix?.lowerBound ?? name.endIndex
        return String(name[..<pos]) + "(" + length + (scale.isEmpty ? "" : "," + scale) + ")" + name[pos...]
    }
}

private struct FieldDraft {
    var value: DesignColumn
    var type: TypeParts

    init(_ column: DesignColumn) {
        value = column
        type = TypeParts(column.type)
    }

    func editable(_ part: FieldPart, kind: DBKind) -> Bool {
        let source = value.original
        if source?.generated == true || source?.extra.localizedCaseInsensitiveContains("IDENTITY") == true { return false }
        if kind == .sqlServer, let source {
            guard !source.pk else { return false }
            return part == .type || part == .required || (part == .length && type.sized) || (part == .scale && type.decimal)
        }
        if kind != .mysql && source != nil { return part == .name }
        switch part {
        case .generated: return false
        case .key: return kind == .mysql
        case .increment: return kind == .mysql && (value.autoIncrement || (type.integer && value.defaultValue == nil))
        case .required: return !value.pk && !value.autoIncrement
        case .defaultValue: return !value.autoIncrement
        case .comment: return kind == .mysql || kind == .postgres
        case .length: return type.sized
        case .scale: return type.decimal || !type.scale.isEmpty
        default: return true
        }
    }

    func text(_ part: FieldPart, kind: DBKind) -> String {
        switch part {
        case .name: return value.name
        case .type: return type.name
        case .length: return type.length
        case .scale: return type.scale
        case .comment: return value.comment
        case .defaultValue: return kind == .mysql && value.defaultValue == "" ? "''" : value.defaultValue ?? ""
        default: return ""
        }
    }

    // Editing ends with the displayed type name, which omits its size.
    // Preserve the untouched database type verbatim, including case and spacing.
    mutating func edit(_ part: FieldPart, _ input: String, kind: DBKind, preset: Bool = false) -> Bool {
        guard editable(part, kind: kind), preset || text(part, kind: kind) != input else { return false }
        if part == .type && value.type == input { return false }
        switch part {
        case .name: value.name = input
        case .type:
            type = TypeParts(input)
            value.type = input
        case .length:
            type.length = input
            value.type = type.full
        case .scale:
            type.scale = input
            value.type = type.full
        case .comment: value.comment = input
        case .defaultValue: value.defaultValue = input.isEmpty ? nil : (kind == .mysql && input == "''" ? "" : input)
        default: return false
        }
        return true
    }
}

private final class DesignRow: NSTableRowView {
    override var interiorBackgroundStyle: NSView.BackgroundStyle { .normal }
    override func drawSelection(in dirtyRect: NSRect) {
        Ink.blue.withAlphaComponent(0.12).setFill()
        dirtyRect.fill()
    }
}

private final class DesignCell: NSView {
    let control: NSControl

    init(_ part: FieldPart, owner: DesignFields) {
        if part.toggle {
            let check = NSButton(checkboxWithTitle: "", target: owner, action: #selector(DesignFields.toggle(_:)))
            check.controlSize = .small
            control = check
        } else {
            let input = part == .type ? NSComboBox() : NSTextField()
            input.font = .systemFont(ofSize: 13)
            input.controlSize = .small
            input.isBordered = false
            input.drawsBackground = false
            input.lineBreakMode = .byTruncatingTail
            input.cell?.isScrollable = true
            input.delegate = owner
            if part == .length || part == .scale { input.alignment = .right }
            if let combo = input as? NSComboBox {
                combo.numberOfVisibleItems = 12
                combo.hasVerticalScroller = true
            }
            control = input
        }
        super.init(frame: .zero)
        control.tag = part.rawValue
        control.setAccessibilityLabel(part == .key ? "主键" : part.title)
        addSubview(control)
    }

    required init?(coder: NSCoder) { fatalError("DesignCell is programmatic") }

    override func layout() {
        super.layout()
        let button = control is NSButton
        let height: CGFloat = button ? 16 : (control is NSComboBox ? 21 : 18)
        let x = button ? floor((bounds.width - 17) / 2) : 6
        control.frame = NSRect(x: x, y: floor((bounds.height - height) / 2),
                               width: max(0, bounds.width - 2 * x), height: height)
    }
}

final class DesignFields: NSView, NSTableViewDelegate, NSTableViewDataSource, NSComboBoxDelegate {
    private let table = NSTableView()
    private var rows: [FieldDraft] = []
    private var kind: DBKind = .mysql
    private var readOnly = true
    private weak var editing: NSTextField?
    private var configuring = false
    var columns: [DesignColumn] { rows.map(\.value) }
    var hasSelection: Bool { rows.indices.contains(table.selectedRow) }
    var onChange: (() -> Void)?
    var onSelectionChange: (() -> Void)?

    init() {
        super.init(frame: .zero)
        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        scroll.autohidesScrollers = true
        scroll.backgroundColor = .white
        table.style = .plain
        table.backgroundColor = .white
        table.gridColor = Ink.line
        table.gridStyleMask = [.solidHorizontalGridLineMask, .solidVerticalGridLineMask]
        table.rowHeight = 27
        table.intercellSpacing = NSSize(width: 1, height: 1)
        table.columnAutoresizingStyle = .noColumnAutoresizing
        table.allowsColumnReordering = false
        table.focusRingType = .none
        table.headerView = NSTableHeaderView(frame: NSRect(x: 0, y: 0, width: 0, height: 29))
        for part in FieldPart.allCases {
            let column = NSTableColumn(identifier: .init(String(part.rawValue)))
            column.title = part.title
            column.headerCell.alignment = part.toggle ? .center : .left
            column.headerCell.font = .systemFont(ofSize: 12, weight: .medium)
            column.minWidth = part.toggle ? part.width : 48
            column.width = part.width
            column.resizingMask = .userResizingMask
            table.addTableColumn(column)
        }
        table.delegate = self
        table.dataSource = self
        scroll.documentView = table
        fill(scroll)
    }

    required init?(coder: NSCoder) { fatalError("DesignFields is programmatic") }

    func load(_ fields: [DesignColumn], kind: DBKind, readOnly: Bool) {
        editing?.abortEditing()
        table.deselectAll(nil)
        self.kind = kind
        self.readOnly = readOnly
        rows = fields.map(FieldDraft.init)
        table.reloadData()
    }

    func add() { append(at: rows.count) }
    func insert() { append(at: kind == .mysql && hasSelection ? table.selectedRow : rows.count) }

    private func append(at index: Int) {
        guard !readOnly else { return }
        window?.makeFirstResponder(table)
        var column = DesignColumn()
        if kind == .sqlite { column.type = "TEXT" }
        if kind == .sqlServer { column.type = "NVARCHAR(255)" }
        rows.insert(FieldDraft(column), at: index)
        table.reloadData()
        select(index)
        table.scrollColumnToVisible(0)
        if let cell = table.view(atColumn: 0, row: index, makeIfNecessary: true) as? DesignCell {
            (cell.control as? NSTextField)?.selectText(nil)
        }
        onChange?()
    }

    func remove() {
        guard !readOnly, hasSelection else { return }
        window?.makeFirstResponder(table)
        let index = table.selectedRow
        guard rows.indices.contains(index) else { return }
        rows.remove(at: index)
        table.reloadData()
        select(min(index, rows.count - 1))
        onChange?()
    }

    private func select(_ index: Int) {
        guard rows.indices.contains(index) else { return }
        table.selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        table.scrollRowToVisible(index)
    }

    func numberOfRows(in tableView: NSTableView) -> Int { rows.count }
    func tableViewSelectionDidChange(_ notification: Notification) { onSelectionChange?() }

    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        let id = NSUserInterfaceItemIdentifier("design.row")
        let view = table.makeView(withIdentifier: id, owner: self) as? DesignRow ?? DesignRow()
        view.identifier = id
        view.backgroundColor = row.isMultiple(of: 2) ? .white : Ink.gray
        return view
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard let id = tableColumn?.identifier, let index = Int(id.rawValue), let part = FieldPart(rawValue: index),
              rows.indices.contains(row) else { return nil }
        let cell = table.makeView(withIdentifier: id, owner: self) as? DesignCell ?? DesignCell(part, owner: self)
        cell.identifier = id
        configure(cell.control, row, part)
        return cell
    }

    private var types: [String] {
        switch kind {
        case .sqlServer: return DBKind.sqlServerTypes
        case .mysql:
            return ["INT", "BIGINT", "SMALLINT", "TINYINT", "DECIMAL(12,2)", "DOUBLE", "FLOAT", "BOOLEAN", "DATE", "DATETIME",
                    "TIMESTAMP", "TIMESTAMP(3)", "TIME", "VARCHAR(255)", "CHAR(32)", "TEXT", "LONGTEXT", "BLOB", "JSON"]
        case .postgres:
            return ["INTEGER", "BIGINT", "SMALLINT", "NUMERIC(12,2)", "DOUBLE PRECISION", "BOOLEAN", "DATE", "TIMESTAMP",
                    "TIMESTAMPTZ", "TIME", "VARCHAR(255)", "TEXT", "BYTEA", "JSONB", "UUID"]
        case .sqlite: return ["INTEGER", "TEXT", "REAL", "NUMERIC", "BLOB", "BOOLEAN", "DATE", "DATETIME"]
        }
    }

    private func configure(_ control: NSControl, _ row: Int, _ part: FieldPart) {
        configuring = true
        defer { configuring = false }
        let draft = rows[row], value = draft.value
        let enabled = !readOnly && draft.editable(part, kind: kind)
        if let button = control as? NSButton {
            button.isEnabled = enabled
            let on: Bool
            switch part {
            case .required: on = !value.nullable
            case .generated: on = value.original?.generated == true
            case .key: on = value.pk
            default: on = value.autoIncrement
            }
            button.state = on ? .on : .off
            button.toolTip = part == .key ? "主键" : part.title
            if part == .increment && kind == .mysql && !enabled {
                button.toolTip = "自增需要整数类型且不能设置默认值"
            }
        } else if let field = control as? NSTextField {
            if let combo = field as? NSComboBox {
                combo.removeAllItems()
                combo.addItems(withObjectValues: types)
                combo.isEnabled = enabled
            }
            field.isEditable = enabled
            field.isSelectable = true
            field.textColor = enabled ? Ink.dark : Ink.sub
            field.stringValue = draft.text(part, kind: kind)
            field.toolTip = part == .defaultValue && enabled
                ? (kind == .mysql ? "留空表示无默认值，两个单引号表示空字符串" : "数字、单引号文本、TRUE/FALSE、NULL 或 CURRENT_TIMESTAMP，留空表示无默认值")
                : field.stringValue
        }
    }

    private func refreshControls(_ row: Int, except sender: NSControl) {
        for part in FieldPart.allCases where part.rawValue != sender.tag {
            if let cell = table.view(atColumn: part.rawValue, row: row, makeIfNecessary: false) as? DesignCell {
                configure(cell.control, row, part)
            }
        }
    }

    @objc fileprivate func toggle(_ sender: NSButton) {
        let row = table.row(for: sender)
        guard !readOnly, rows.indices.contains(row), let part = FieldPart(rawValue: sender.tag),
              rows[row].editable(part, kind: kind) else { return }
        select(row)
        let on = sender.state == .on
        switch part {
        case .required: rows[row].value.nullable = !on
        case .key: rows[row].value.pk = on
        case .increment: rows[row].value.autoIncrement = on
        default: return
        }
        if rows[row].value.pk || rows[row].value.autoIncrement { rows[row].value.nullable = false }
        refreshControls(row, except: sender)
        onChange?()
    }

    func controlTextDidBeginEditing(_ notification: Notification) {
        guard let field = notification.object as? NSTextField else { return }
        editing = field
        select(table.row(for: field))
    }

    func controlTextDidChange(_ notification: Notification) {
        guard let field = notification.object as? NSTextField else { return }
        update(field, field.currentEditor()?.string ?? field.stringValue)
    }

    func controlTextDidEndEditing(_ notification: Notification) {
        guard let field = notification.object as? NSTextField else { return }
        editing = nil
        update(field, field.stringValue)
        let row = table.row(for: field)
        if field is NSComboBox, rows.indices.contains(row) { field.stringValue = rows[row].type.name }
    }

    func comboBoxSelectionDidChange(_ notification: Notification) {
        guard !configuring, let combo = notification.object as? NSComboBox,
              let type = combo.objectValueOfSelectedItem as? String else { return }
        select(table.row(for: combo))
        update(combo, type, preset: true)
    }

    private func update(_ field: NSTextField, _ input: String, preset: Bool = false) {
        let row = table.row(for: field)
        guard !configuring, !readOnly, rows.indices.contains(row), let part = FieldPart(rawValue: field.tag),
              rows[row].edit(part, input, kind: kind, preset: preset) else { return }
        if part == .type { refreshControls(row, except: field) }
        if part == .defaultValue,
           let cell = table.view(atColumn: FieldPart.increment.rawValue, row: row, makeIfNecessary: false) as? DesignCell {
            configure(cell.control, row, .increment)
        }
        onChange?()
    }
}
