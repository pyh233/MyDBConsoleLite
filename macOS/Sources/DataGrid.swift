import AppKit

private enum GridStyle {
    static let ink = NSColor(srgbRed: 0.14, green: 0.19, blue: 0.26, alpha: 1)
    static let muted = NSColor(srgbRed: 0.43, green: 0.49, blue: 0.57, alpha: 1)
    static let blue = NSColor(srgbRed: 0.12, green: 0.43, blue: 0.85, alpha: 1)
    static let divider = NSColor(srgbRed: 0.88, green: 0.90, blue: 0.93, alpha: 1)
    static let header = NSColor(srgbRed: 0.954, green: 0.963, blue: 0.976, alpha: 1)
    static let stripe = NSColor(srgbRed: 0.981, green: 0.986, blue: 0.994, alpha: 1)
    static let selected = NSColor(srgbRed: 0.88, green: 0.93, blue: 1, alpha: 1)
    static let font = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .regular)
    static let sqlFont = NSFont.monospacedSystemFont(ofSize: 12, weight: .regular)
    static let small = NSFont.monospacedDigitSystemFont(ofSize: 11, weight: .medium)
    static let label = NSFont.systemFont(ofSize: 12, weight: .semibold)
    static let compactHeaderHeight: CGFloat = 31
    static let detailedHeaderHeight: CGFloat = 43
    static let left = paragraph(.left)
    static let right = paragraph(.right)
    static let center = paragraph(.center)

    private static func paragraph(_ alignment: NSTextAlignment) -> NSParagraphStyle {
        let style = NSMutableParagraphStyle()
        style.alignment = alignment
        style.lineBreakMode = .byTruncatingTail
        return style
    }

    static func textRect(_ rect: NSRect, font: NSFont) -> NSRect {
        let h = ceil(font.ascender - font.descender + font.leading)
        return NSRect(x: rect.minX, y: floor(rect.midY - h / 2), width: rect.width, height: h + 1)
    }

    static func draw(_ string: String, in rect: NSRect, font: NSFont, color: NSColor, style: NSParagraphStyle) {
        guard rect.width > 0 else { return }
        (string as NSString).draw(in: textRect(rect, font: font), withAttributes: [.font: font, .foregroundColor: color, .paragraphStyle: style])
    }
}

private enum FieldKind {
    case number, date, boolean, json, binary, text

    init(type: String, values: [String]) {
        let name = type.lowercased()
        if ["int", "float", "double", "decimal", "numeric", "real", "money", "serial", "number"].contains(where: name.hasPrefix) ||
            ["bigint", "smallint", "tinyint", "mediumint", "bigserial", "smallserial"].contains(where: name.hasPrefix) {
            self = .number
        } else if name.hasPrefix("date") || name.hasPrefix("time") || name == "year" {
            self = .date
        } else if name.hasPrefix("bool") || name == "bit" {
            self = .boolean
        } else if name.hasPrefix("json") {
            self = .json
        } else if name.contains("blob") || name.contains("binary") || name == "bytea" {
            self = .binary
        } else if name.isEmpty && !values.isEmpty && values.allSatisfy({ Double($0) != nil }) {
            self = .number
        } else {
            self = .text
        }
    }

    var icon: String {
        switch self {
        case .number: return "number"
        case .date: return "calendar"
        case .boolean: return "checkmark.square"
        case .json: return "curlybraces"
        case .binary: return "paperclip"
        case .text: return "t.square"
        }
    }
}

private final class GridHeader: NSTableHeaderCell {
    var symbol: NSImage?
    var direction: NSImage?
    var fieldType = ""
    var indexColumn = false

    // AppKit copies the first header to paint the corner above the scroller.
    // Create a new Swift instance so its strong image references have independent lifetimes.
    override func copy(with zone: NSZone? = nil) -> Any {
        let other = GridHeader(textCell: stringValue)
        other.symbol = symbol
        other.direction = direction
        other.fieldType = fieldType
        other.indexColumn = indexColumn
        return other
    }

    static func icon(_ name: String, color: NSColor) -> NSImage? {
        let config = NSImage.SymbolConfiguration(pointSize: 11, weight: .medium)
            .applying(.init(paletteColors: [color]))
        return NSImage(systemSymbolName: name, accessibilityDescription: nil)?.withSymbolConfiguration(config)
    }

    override func draw(withFrame frame: NSRect, in controlView: NSView) {
        (isHighlighted || direction != nil ? GridStyle.selected : GridStyle.header).setFill()
        frame.fill()
        GridStyle.divider.setFill()
        NSRect(x: frame.maxX - 1, y: frame.minY, width: 1, height: frame.height).fill()
        NSRect(x: frame.minX, y: frame.maxY - 1, width: frame.width, height: 1).fill()
        guard !stringValue.isEmpty else { return }
        var title = frame.insetBy(dx: 8, dy: 0)
        var detail = title
        if !fieldType.isEmpty {
            let top: CGRectEdge = controlView.isFlipped ? .minYEdge : .maxYEdge
            (title, detail) = title.insetBy(dx: 0, dy: 5).divided(atDistance: 17, from: top)
        }
        func drawIcon(_ image: NSImage, at x: CGFloat, midY: CGFloat) {
            let size = image.size
            let rect = NSRect(x: x, y: floor(midY - size.height / 2), width: size.width, height: size.height)
            image.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
        }
        if let symbol {
            drawIcon(symbol, at: detail.minX, midY: detail.midY)
            detail = detail.divided(atDistance: symbol.size.width + 5, from: .minXEdge).remainder
        }
        if fieldType.isEmpty {
            title = detail
        } else {
            GridStyle.draw(fieldType, in: detail, font: GridStyle.small, color: GridStyle.blue, style: GridStyle.left)
        }
        if let direction {
            drawIcon(direction, at: title.maxX - direction.size.width, midY: title.midY)
            title.size.width -= direction.size.width + 4
        }
        GridStyle.draw(stringValue, in: title, font: GridStyle.label,
                       color: indexColumn ? GridStyle.muted : (direction == nil ? GridStyle.ink : GridStyle.blue),
                       style: indexColumn ? GridStyle.center : GridStyle.left)
    }
}

private final class GridRow: NSTableRowView {
    override var interiorBackgroundStyle: NSView.BackgroundStyle { .normal }
    override func drawSelection(in dirtyRect: NSRect) {
        GridStyle.selected.setFill()
        dirtyRect.fill()
    }
}

// No NSTextFields or per-cell constraints on the scrolling path.
private final class GridCell: NSView {
    var value: String?
    var sqlPreview: NSAttributedString?
    var isTableName = false
    private static let tableIcon = symbol("tablecells.fill", GridStyle.blue, 13)
    var isNumber = false
    var isIndex = false
    var active = false { didSet { if oldValue != active { needsDisplay = true } } }
    override var isFlipped: Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        if isIndex {
            GridStyle.muted.withAlphaComponent(0.05).setFill()
            bounds.fill()
        } else if active {
            NSColor.white.withAlphaComponent(0.56).setFill()
            bounds.fill()
            GridStyle.blue.setStroke()
            let path = NSBezierPath(rect: bounds.insetBy(dx: 0.75, dy: 0.75))
            path.lineWidth = 1.5
            path.stroke()
        }
        var box = bounds.insetBy(dx: isIndex ? 3 : 9, dy: 0)
        if let sqlPreview {
            sqlPreview.draw(in: GridStyle.textRect(box, font: GridStyle.sqlFont))
            return
        }
        if isTableName, let icon = Self.tableIcon {
            let rect = NSRect(x: box.minX, y: floor(box.midY - icon.size.height / 2), width: icon.size.width, height: icon.size.height)
            icon.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
            box = box.divided(atDistance: icon.size.width + 6, from: .minXEdge).remainder
        }
        let blank = value == nil
        GridStyle.draw(value ?? "NULL", in: box,
                       font: (isIndex || blank) ? GridStyle.small : GridStyle.font,
                       color: blank || isIndex ? GridStyle.muted : GridStyle.ink,
                       style: isIndex ? GridStyle.center : (isNumber && !blank ? GridStyle.right : GridStyle.left))
    }
}

private final class GridTable: NSTableView {
    weak var grid: DataGrid?

    override func mouseDown(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        grid?.focusColumn(column(at: p) - 1)
        super.mouseDown(with: event)
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let point = convert(event.locationInWindow, from: nil)
        let index = row(at: point)
        guard index >= 0 else { return nil }
        window?.makeFirstResponder(self)
        grid?.focusColumn(column(at: point) - 1)
        if !selectedRowIndexes.contains(index) {
            selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        }
        return grid?.menuForSelection()
    }

    @objc func copy(_ sender: Any?) { grid?.copySelection() }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if window?.firstResponder === self, event.charactersIgnoringModifiers?.lowercased() == "c" {
            let modifiers = event.modifierFlags.intersection([.command, .shift, .control, .option])
            if modifiers == .command {
                grid?.copySelection()
                return true
            } else if modifiers == [.command, .shift] {
                grid?.copyRows(includeHeaders: true)
                return true
            }
        }
        return super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        if event.modifierFlags.isDisjoint(with: [.command, .option, .control]), !selectedRowIndexes.isEmpty, let grid {
            switch event.keyCode {
            case 123, 124: // arrows
                let next = (grid.selectedColumn ?? -1) + (event.keyCode == 123 ? -1 : 1)
                let column = min(numberOfColumns - 2, max(grid.objectList ? 0 : -1, next))
                grid.focusColumn(column)
                scrollColumnToVisible(column + 1)
                return
            case 36, 76: grid.openCell(); return
            case 49: grid.previewCell(); return
            default: break
            }
        }
        super.keyDown(with: event)
    }
}

final class DataGrid: NSView, NSTableViewDataSource, NSTableViewDelegate {
    var onMenu: ((NSMenu, Int) -> Void)?
    var onFilter: ((NSMenu, Int, Int) -> Void)?
    private var findTask: Task<Void,Never>?
    private var searchText = ""
    var onSort: ((String) -> Void)?
    var onEdit: ((Int, Int) -> Void)?
    var onSelectionChange: (() -> Void)?
    var rowOffset = 0
    var sqlColumn: Int?
    var objectList = false
    var selectedRows: IndexSet { table.selectedRowIndexes }
    private(set) var selectedColumn: Int?

    private var data = QueryResult()
    private var kinds: [FieldKind] = []
    private var rowToolTips: [String] = []
    private var sqlPreviews: [Int: NSAttributedString] = [:]
    private var oldHeaderHeight: CGFloat?
    private var scroll = NSScrollView()
    private var table = GridTable()
    private var parkedOrigin: NSPoint?
    private let empty = NSTextField(labelWithString: "")
    private weak var activeCell: GridCell?
    private let cellID = NSUserInterfaceItemIdentifier("grid.value")
    private let rowID = NSUserInterfaceItemIdentifier("grid.row")

    init() {
        super.init(frame: .zero)
        appearance = NSAppearance(named: .aqua)
        configureViewport()
        scroll.frame = bounds
        addSubview(scroll)
        empty.font = NSFont.systemFont(ofSize: 13)
        empty.textColor = GridStyle.muted
        empty.alignment = .center
        empty.lineBreakMode = .byTruncatingTail
        empty.translatesAutoresizingMaskIntoConstraints = false
        empty.isHidden = true
        addSubview(empty)
        NSLayoutConstraint.activate([
            empty.centerXAnchor.constraint(equalTo: centerXAnchor),
            empty.centerYAnchor.constraint(equalTo: centerYAnchor, constant: 10),
            empty.widthAnchor.constraint(lessThanOrEqualTo: widthAnchor, multiplier: 0.9)
        ])
    }

    private func configureViewport() {
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .noBorder
        scroll.backgroundColor = .white
        scroll.autoresizingMask = [.width, .height]
        table.grid = self
        table.style = .plain
        table.backgroundColor = .white
        table.gridColor = GridStyle.divider
        table.gridStyleMask = [.solidHorizontalGridLineMask, .solidVerticalGridLineMask]
        table.rowHeight = 26
        table.intercellSpacing = NSSize(width: 1, height: 1)
        table.columnAutoresizingStyle = .noColumnAutoresizing
        table.selectionHighlightStyle = .regular
        table.allowsColumnResizing = true
        table.allowsColumnReordering = false
        table.allowsMultipleSelection = true
        table.allowsTypeSelect = false
        table.focusRingType = .none
        table.headerView = NSTableHeaderView(frame: NSRect(x: 0, y: 0, width: 0, height: GridStyle.compactHeaderHeight))
        table.cornerView = NSView().bg(GridStyle.header)
        table.delegate = self
        table.dataSource = self
        table.target = self
        table.doubleAction = #selector(doubleClick)
        scroll.documentView = table
    }

    // A detached NSTableView retains its visible cells and backing storage.
    // Keep the model, actual columns and selection in a zero-sized viewport.
    func parkViewport() {
        findTask?.cancel()
        guard window == nil, scroll.superview != nil, !data.rows.isEmpty else { return }
        parkedOrigin = scroll.contentView.bounds.origin
        let previous = table
        let selection = previous.selectedRowIndexes
        let height = previous.headerView?.frame.height ?? GridStyle.compactHeaderHeight
        previous.delegate = nil
        previous.dataSource = nil
        scroll.removeFromSuperview()
        scroll.documentView = nil
        table = GridTable()
        scroll = NSScrollView()
        configureViewport()
        table.delegate = nil
        table.headerView?.setFrameSize(NSSize(width: 0, height: height))
        for column in previous.tableColumns {
            previous.removeTableColumn(column)
            table.addTableColumn(column)
        }
        table.reloadData()
        table.selectRowIndexes(selection, byExtendingSelection: false)
        table.delegate = self
        sqlPreviews.removeAll()
    }

    func restoreViewport() {
        guard scroll.superview == nil else { return }
        scroll.frame = bounds
        addSubview(scroll, positioned: .below, relativeTo: empty)
        scroll.layoutSubtreeIfNeeded()
        if let origin = parkedOrigin {
            scroll.contentView.scroll(to: origin)
            scroll.reflectScrolledClipView(scroll.contentView)
            parkedOrigin = nil
        }
        drawFocus()
    }

    required init?(coder: NSCoder) { fatalError("Use init()") }

    override func viewWillDraw() {
        super.viewWillDraw()
        // A background tab can keep the old clip inset until AppKit attaches it
        // to a window. Correct that old top position once, before the first paint.
        guard let previous = oldHeaderHeight else { return }
        let clip = scroll.contentView
        guard clip.contentInsets.top == table.headerView?.frame.height else { return }
        oldHeaderHeight = nil
        guard abs(clip.bounds.minY + previous) < 0.5 else { return }
        clip.scroll(to: NSPoint(x: clip.bounds.minX, y: -clip.contentInsets.top))
        scroll.reflectScrolledClipView(clip)
    }

    // Keep the live header and user-adjusted widths while a new page is loading.
    func clearRows() {
        findTask?.cancel()
        searchText = ""
        parkedOrigin = nil
        table.deselectAll(nil)
        selectedColumn = nil
        data = QueryResult(columns: data.columns)
        rowToolTips = []
        sqlPreviews.removeAll()
        table.reloadData()
        empty.stringValue = "暂无结果"
        empty.isHidden = false
    }

    func display(_ result: QueryResult, types: [String] = [], comments: [String] = [],
                 primaryKeys: Set<String> = [], sortColumn: String? = nil, ascending: Bool = true,
                 rowToolTips: [String] = []) {
        findTask?.cancel()
        searchText = ""
        let sameColumns = result.columns == data.columns && !result.columns.isEmpty
        let previousX = sameColumns ? (parkedOrigin?.x ?? scroll.contentView.bounds.minX) : 0
        parkedOrigin = nil
        table.deselectAll(nil)
        selectedColumn = nil
        if !sameColumns {
            for column in table.tableColumns { table.removeTableColumn(column) }
        }
        data = result
        self.rowToolTips = rowToolTips
        sqlPreviews.removeAll()
        kinds.removeAll(keepingCapacity: true)
        let hasTypes = types.prefix(result.columns.count).contains { !$0.isEmpty }
        let height = hasTypes ? GridStyle.detailedHeaderHeight : GridStyle.compactHeaderHeight
        if let view = table.headerView, view.frame.height != height {
            oldHeaderHeight = view.frame.height
            view.setFrameSize(NSSize(width: view.frame.width, height: height))
            // Recompute the clip view's top inset before scrolling to the first row.
            scroll.tile()
        }
        if !result.columns.isEmpty {
            if !sameColumns {
                let column = NSTableColumn(identifier: .init("-1"))
                let header = GridHeader(textCell: "#")
                header.indexColumn = true
                column.headerCell = header
                column.resizingMask = []
                table.addTableColumn(column)
            }
            table.tableColumns[0].width = max(44, CGFloat(String(rowOffset + result.rows.count).count * 8 + 14))
        }
        for (index, name) in result.columns.enumerated() {
            let type = types.indices.contains(index) ? types[index] : ""
            let samples = result.rows.prefix(32).compactMap { row -> String? in
                guard row.indices.contains(index), let value = row[index] else { return nil }
                return String(value.prefix(48))
            }
            let kind = FieldKind(type: type, values: samples)
            kinds.append(kind)
            let column = sameColumns ? table.tableColumns[index + 1] : NSTableColumn(identifier: .init(String(index)))
            let header = GridHeader(textCell: name)
            header.fieldType = type
            let primary = primaryKeys.contains(name)
            if !objectList {
                header.symbol = GridHeader.icon(primary ? "key.fill" : kind.icon,
                                               color: primary ? NSColor.systemOrange : (type.isEmpty ? GridStyle.muted : GridStyle.blue))
            }
            if name == sortColumn {
                header.direction = GridHeader.icon(ascending ? "chevron.up" : "chevron.down", color: GridStyle.blue)
            }
            column.headerCell = header
            let comment = comments.indices.contains(index) ? comments[index].trimmingCharacters(in: .whitespacesAndNewlines) : ""
            let metadata = [name, type, primary ? "主键" : ""].filter { !$0.isEmpty }.joined(separator: " · ")
            column.headerToolTip = comment.isEmpty ? metadata : comment + "\n" + metadata
            if !sameColumns {
                column.minWidth = 58
                column.resizingMask = .userResizingMask
                let title = (name as NSString).size(withAttributes: [.font: GridStyle.label]).width + (type.isEmpty ? 55 : 36)
                let detail = (type as NSString).size(withAttributes: [.font: GridStyle.small]).width + 40
                let font = index == sqlColumn ? GridStyle.sqlFont : GridStyle.font
                let sample = samples.reduce(CGFloat(0)) { max($0, ($1 as NSString).size(withAttributes: [.font: font]).width) }
                if objectList {
                    column.width = objectColumnWidth(name, sample: sample)
                } else {
                    column.width = min(index == sqlColumn ? 560 : 310, ceil(max(title, detail, sample + 25, kind == .number ? 79 : 104)))
                }
                table.addTableColumn(column)
            }
        }

        table.tableColumns.first?.isHidden = objectList
        table.reloadData()
        table.headerView?.needsDisplay = true
        scroll.layoutSubtreeIfNeeded()
        let origin = NSPoint(x: previousX, y: -height)
        if scroll.superview == nil { parkedOrigin = origin }
        scroll.contentView.scroll(to: origin)
        scroll.reflectScrolledClipView(scroll.contentView)
        empty.stringValue = result.message.isEmpty ? (result.columns.isEmpty ? "暂无结果" : "没有符合条件的记录") : result.message
        empty.isHidden = !result.rows.isEmpty
    }

    // Visit only the displayed page. Never build a second searchable copy of its strings.
    func find(next: Bool = false) {
        guard !isHidden, !data.rows.isEmpty, !data.columns.isEmpty else { NSSound.beep(); return }
        let term: String
        if next && !searchText.isEmpty { term = searchText }
        else {
            guard let value = prompt("查找当前结果", "仅搜索已加载的 \(data.rows.count) 行。按 ⌘G 查找下一个。", searchText),
                  !value.isEmpty else { return }
            term = value
        }
        findMatch(term)
    }

    func findMatch(_ term: String) {
        findTask?.cancel()
        let rows = data.rows, width = data.columns.count
        guard !term.isEmpty, !rows.isEmpty, width > 0 else { return }
        let start = term == searchText && selectedRows.count == 1
            ? (selectedRows.first ?? 0) * width + (selectedColumn ?? -1) + 1 : 0
        searchText = term
        findTask = Task { @MainActor [weak self] in
            // Yield between chunks so a refresh/close can interrupt a long search.
            let count = rows.count * width
            var bytes = 0
            for step in 0..<count {
                if step.isMultiple(of: 512) || bytes > 128 * 1024 {
                    await Task.yield()
                    guard !Task.isCancelled, self?.window != nil else { return }
                    bytes = 0
                }
                let index = (start + step) % count
                let row = index / width, column = index % width
                guard rows[row].indices.contains(column) else { continue }
                let value = rows[row][column] ?? "NULL"
                bytes += value.utf8.count
                if value.range(of: term, options: .caseInsensitive) != nil {
                    self?.focusColumn(column)
                    self?.selectRow(row)
                    self?.table.scrollColumnToVisible(column+1)
                    self?.drawFocus()
                    return
                }
            }
            if !Task.isCancelled, self?.window?.isKeyWindow == true { warn("当前已加载的数据中没有匹配项。", "查找当前结果") }
        }
    }

    func selectRow(_ index: Int) {
        guard data.rows.indices.contains(index) else { return }
        table.selectRowIndexes(IndexSet(integer: index), byExtendingSelection: false)
        table.scrollRowToVisible(index)
    }

    func numberOfRows(in tableView: NSTableView) -> Int { data.rows.count }

    private func objectColumnWidth(_ name: String, sample: CGFloat) -> CGFloat {
        func width(_ text: String) -> CGFloat {
            ceil((text as NSString).size(withAttributes: [.font: GridStyle.font]).width) + 22
        }
        let fit = ceil(sample) + 22
        switch name {
        case "名称": return min(300, max(156, fit + 24))
        case "行": return max(width("999,999,999"), fit)
        case "数据长度": return min(150, max(92, fit))
        case "引擎": return min(128, max(72, fit))
        case "创建日期", "修改日期": return max(width("2000-12-31 23:59:59"), fit)
        case "排序规则": return min(250, max(120, fit))
        default: return min(310, max(128, fit))
        }
    }

    private func sqlPreview(_ value: String, row: Int) -> NSAttributedString {
        if let cached = sqlPreviews[row] { return cached }
        // Tokenize before flattening so a line comment ends at the original newline.
        let text = NSMutableAttributedString(attributedString: attributedSQL(String(value.prefix(256)), font: GridStyle.sqlFont))
        for (original, replacement) in [("\r", ""), ("\n", " ↵ "), ("\t", "  ")] {
            text.mutableString.replaceOccurrences(of: original, with: replacement, options: .literal,
                                                  range: NSRange(location: 0, length: text.length))
        }
        if text.length > 0 {
            text.addAttribute(.paragraphStyle, value: GridStyle.left, range: NSRange(location: 0, length: text.length))
        }
        sqlPreviews[row] = text
        return text
    }

    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        let view = table.makeView(withIdentifier: rowID, owner: self) as? GridRow ?? GridRow()
        view.identifier = rowID
        view.backgroundColor = row.isMultiple(of: 2) ? .white : GridStyle.stripe
        return view
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard let id = tableColumn?.identifier.rawValue, let index = Int(id), data.rows.indices.contains(row) else { return nil }
        let cell = table.makeView(withIdentifier: cellID, owner: self) as? GridCell ?? GridCell()
        cell.identifier = cellID
        cell.toolTip = rowToolTips.indices.contains(row) && !rowToolTips[row].isEmpty ? rowToolTips[row] : nil
        cell.isIndex = index == -1
        cell.isTableName = objectList && index == 0
        cell.isNumber = objectList ? (index == 1 || index == 2) : (kinds.indices.contains(index) && kinds[index] == .number)
        cell.sqlPreview = nil
        cell.active = selectedColumn == index && selectedRows.count == 1 && table.selectedRow == row
        if cell.active { activeCell = cell }
        if cell.isIndex {
            cell.value = String(rowOffset + row + 1)
        } else {
            let value = data.rows[row].indices.contains(index) ? data.rows[row][index] : nil
            if index == sqlColumn, let value {
                let preview = sqlPreview(value, row: row)
                cell.sqlPreview = preview
                cell.value = preview.string
            } else {
                cell.value = value.map { String($0.prefix(256)).replacingOccurrences(of: "\r", with: "")
                    .replacingOccurrences(of: "\n", with: " ↵ ").replacingOccurrences(of: "\t", with: "  ") }
            }
        }
        cell.setAccessibilityElement(true)
        cell.setAccessibilityRole(.staticText)
        cell.setAccessibilityValue(cell.value ?? "NULL")
        cell.needsDisplay = true
        return cell
    }

    func tableView(_ tableView: NSTableView, didClick tableColumn: NSTableColumn) {
        guard let index = Int(tableColumn.identifier.rawValue) else { return }
        if index < 0 { table.selectAll(nil) }
        else if data.columns.indices.contains(index) { onSort?(data.columns[index]) }
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        drawFocus()
        onSelectionChange?()
    }

    fileprivate func focusColumn(_ index: Int) {
        selectedColumn = data.columns.indices.contains(index) ? index : nil
        drawFocus()
    }

    private func drawFocus() {
        activeCell?.active = false
        activeCell = nil
        guard let column = selectedColumn, selectedRows.count == 1, let row = selectedRows.first,
              row < table.numberOfRows, column + 1 < table.numberOfColumns else { return }
        activeCell = table.view(atColumn: column + 1, row: row, makeIfNecessary: false) as? GridCell
        activeCell?.active = true
    }

    @objc private func doubleClick() {
        guard table.clickedRow >= 0, table.clickedColumn > 0 else { return }
        openCell()
    }

    @objc fileprivate func openCell() {
        guard let column = selectedColumn, selectedRows.count == 1, let row = selectedRows.first else { return }
        if let onEdit { onEdit(row, column) } else { previewCell() }
    }

    private var currentValue: String? {
        guard let column = selectedColumn, let row = selectedRows.first,
              data.rows.indices.contains(row), data.rows[row].indices.contains(column) else { return nil }
        return data.rows[row][column]
    }

    @objc fileprivate func previewCell() {
        guard let column = selectedColumn, selectedRows.count == 1 else { return }
        let panel = NSAlert()
        panel.messageText = data.columns[column]
        panel.addButton(withTitle: "关闭")
        panel.addButton(withTitle: "复制")
        let area = NSScrollView(frame: NSRect(x: 0, y: 0, width: 470, height: 220))
        area.borderType = .bezelBorder
        area.hasVerticalScroller = true
        let text = NSTextView(frame: area.contentView.bounds)
        text.isEditable = false
        text.isRichText = false
        text.autoresizingMask = .width
        text.textContainer?.widthTracksTextView = true
        text.textContainerInset = NSSize(width: 7, height: 7)
        text.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        let value = currentValue ?? "NULL"
        text.string = value
        if column == sqlColumn { highlightSQL(text) }
        area.documentView = text
        panel.accessoryView = area
        if panel.runModal() == .alertSecondButtonReturn { put(value) }
    }

    fileprivate func menuForSelection() -> NSMenu {
        let menu = NSMenu()
        func add(_ title: String, _ action: Selector) {
            menu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
        if selectedRows.count == 1, let row = selectedRows.first { onMenu?(menu,row) }
        if selectedColumn != nil {
            if selectedRows.count == 1 {
                if onEdit != nil && onMenu == nil { add(sqlColumn != nil ? "打开查询" : "编辑单元格…", #selector(openCell)) }
                if let row = selectedRows.first, let column = selectedColumn { onFilter?(menu,row,column) }
                add("查看完整内容…", #selector(previewCell))
                add("复制单元格", #selector(copyCell))
            }
            add("复制列名", #selector(copyName))
            menu.addItem(.separator())
        }
        add("复制所选行", #selector(copySelectedRows))
        add("复制所选行及列名", #selector(copyWithHeaders))
        return menu
    }

    private func put(_ string: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(string, forType: .string)
    }

    func copySelection() {
        if selectedRows.count == 1 && selectedColumn != nil { copyCell() }
        else { copyRows() }
    }

    @objc private func copyCell() { put(currentValue ?? "NULL") }
    @objc private func copyName() { if let selectedColumn { put(data.columns[selectedColumn]) } }
    @objc private func copySelectedRows() { copyRows() }
    @objc private func copyWithHeaders() { copyRows(includeHeaders: true) }

    func copyRows(includeHeaders: Bool = false, allIfEmpty: Bool = false) {
        let rows = allIfEmpty && selectedRows.isEmpty ? IndexSet(integersIn:data.rows.indices) : selectedRows
        guard !rows.isEmpty else { return }
        func escape(_ value: String?) -> String {
            guard let value else { return "NULL" }
            if value.contains("\t") || value.contains("\n") || value.contains("\r") || value.contains("\"") {
                return "\"" + value.replacingOccurrences(of: "\"", with: "\"\"") + "\""
            }
            return value
        }
        var lines = [String]()
        if includeHeaders { lines.append(data.columns.map { escape($0) }.joined(separator: "\t")) }
        for row in rows where data.rows.indices.contains(row) {
            lines.append(data.rows[row].map(escape).joined(separator: "\t"))
        }
        put(lines.joined(separator: "\n"))
    }
}
