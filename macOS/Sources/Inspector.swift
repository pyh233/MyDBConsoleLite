import AppKit

private final class InspectorClipView: NSClipView {
    override var isFlipped: Bool { true }
}

final class Inspector: NSView {
    var onClose: (() -> Void)?

    private enum Tab: Int { case info, ddl }
    private enum Content {
        case info([(String, String)])
        case ddl(String)
    }

    private let emptyTitle = textLabel("查看", 13, Ink.dark, .semibold)
    private let emptyPrompt = column([icon("tablecells", Ink.sub, 28).height(36),
                                      textLabel("请选择表或视图", 13, Ink.sub)], 8)
    private let tabs = NSSegmentedControl(labels: ["信息", "DDL"], trackingMode: .selectOne, target: nil, action: nil)
    private let refresh = button("", "arrow.clockwise", tip: "刷新对象信息") {}
    private let copyDDL = button("", "doc.on.doc", Ink.blue, tip: "复制 DDL") {}
    private let infoScroll = NSScrollView()
    private let details = column([], 11)
    private let ddlScroll = NSScrollView()
    private let sql = NSTextView()
    private var session: Session?
    private var relation: Relation?
    private var tab: Tab { tabs.selectedSegment == 1 ? .ddl : .info }

    // Keep each tab's view and scroll position until the selection changes.
    private var loaded = Set<Tab>()
    private var pending = [Tab: UUID]()
    private var generation = UUID()

    convenience init() { self.init(frame: .zero) }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        tabs.selectedSegment = 0
        tabs.controlSize = .small
        tabs.target = self
        tabs.action = #selector(selectTab)
        tabs.setWidth(49, forSegment: 0)
        tabs.setWidth(49, forSegment: 1)
        refresh.handler = { [weak self] in
            guard let self else { return }
            self.inspect(self.session, self.relation, force: true)
        }
        copyDDL.handler = { [weak self] in
            guard let self, self.copyDDL.isEnabled else { return }
            clipboard(self.sql.string)
        }
        let close = button("", "xmark", tip: "关闭对象信息") { [weak self] in self?.onClose?() }
        close.image = symbol("xmark", Ink.sub, 11)
        let header = row([emptyTitle, tabs, space(), copyDDL, refresh, close], 3, 9).height(36).bg(Ink.nav)
        let border = line()
        let body = NSView().bg(.white)
        // Keep the entire pane full-width regardless of the document's intrinsic size.
        for view in [header, border, body] {
            addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
            NSLayoutConstraint.activate([
                view.leadingAnchor.constraint(equalTo: leadingAnchor),
                view.trailingAnchor.constraint(equalTo: trailingAnchor)
            ])
        }
        body.addSubview(emptyPrompt)
        emptyPrompt.alignment = .centerX
        emptyPrompt.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            header.topAnchor.constraint(equalTo: topAnchor),
            border.topAnchor.constraint(equalTo: header.bottomAnchor),
            body.topAnchor.constraint(equalTo: border.bottomAnchor),
            body.bottomAnchor.constraint(equalTo: bottomAnchor),
            emptyPrompt.centerXAnchor.constraint(equalTo: body.centerXAnchor),
            emptyPrompt.centerYAnchor.constraint(equalTo: body.centerYAnchor)
        ])

        let clip = InspectorClipView()
        infoScroll.contentView = clip
        details.edgeInsets = .init(top: 17, left: 15, bottom: 18, right: 15)
        details.translatesAutoresizingMaskIntoConstraints = false
        infoScroll.documentView = details
        NSLayoutConstraint.activate([
            details.topAnchor.constraint(equalTo: clip.topAnchor),
            details.leadingAnchor.constraint(equalTo: clip.leadingAnchor),
            details.widthAnchor.constraint(equalTo: clip.widthAnchor)
        ])

        sql.isEditable = false
        sql.isSelectable = true
        sql.isRichText = false
        sql.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        sql.textContainerInset = NSSize(width: 9, height: 13)
        sql.isHorizontallyResizable = false
        sql.isVerticallyResizable = true
        sql.autoresizingMask = .width
        sql.textContainer?.widthTracksTextView = true
        sql.setAccessibilityLabel("DDL")
        ddlScroll.documentView = sql
        for scroll in [infoScroll, ddlScroll] {
            scroll.hasVerticalScroller = true
            scroll.autohidesScrollers = true
            scroll.backgroundColor = .white
            scroll.horizontalScrollElasticity = .none
            body.fill(scroll)
        }
        clear()
    }

    required init?(coder: NSCoder) { fatalError("Inspector is programmatic") }

    func inspect(_ session: Session?, _ relation: Relation?, force: Bool = false) {
        guard let session, let relation else { clear(); return }
        guard force || self.session !== session || self.relation != relation || self.relation?.comment != relation.comment else { return }
        reset()
        self.session = session
        self.relation = relation
        selectTab()
    }

    func clear() {
        reset()
        session = nil
        relation = nil
        selectTab()
    }

    private func reset() {
        generation = UUID()
        for job in pending.values { session?.cancel(job) }
        pending.removeAll()
        loaded.removeAll()
        details.setViews([], in: .top)
        sql.string = ""
        copyDDL.isEnabled = false
    }

    func showDDL(_ show: Bool) {
        tabs.selectedSegment = show ? 1 : 0
        selectTab()
    }

    @objc private func selectTab() {
        let selected = tab
        let empty = session == nil || relation == nil
        let showSQL = !empty && selected == .ddl
        emptyTitle.isHidden = !empty
        emptyPrompt.isHidden = !empty
        tabs.isHidden = empty
        refresh.isHidden = empty
        infoScroll.isHidden = empty || showSQL
        ddlScroll.isHidden = !showSQL
        copyDDL.isHidden = !showSQL
        refresh.isEnabled = !empty && pending[selected] == nil
        guard let session, let relation, !loaded.contains(selected), pending[selected] == nil else { return }
        refresh.isEnabled = false
        let kind = session.profile.kind, request = generation
        if showSQL {
            displaySQL("正在读取 DDL…", color: Ink.sub)
        } else {
            displayInfo([], message: "正在读取信息…")
        }
        pending[selected] = session.submit({ db -> Content in
            switch selected {
            case .info: return .info(try Catalog.tableInfo(db, kind, relation))
            case .ddl: return .ddl(try Catalog.ddl(db, kind, relation))
            }
        }) { [weak self] result in
            guard let self, self.generation == request else { return }
            self.pending[selected] = nil
            self.loaded.insert(selected)
            if selected == self.tab { self.refresh.isEnabled = true }
            switch result {
            case .success(.info(let rows)):
                self.displayInfo(rows)
            case .success(.ddl(let text)):
                if text.isEmpty { self.displaySQL("未读取到 DDL", color: Ink.sub) }
                else { self.displaySQL(text) }
            case .failure(let error):
                if selected == .ddl { self.displaySQL(error.localizedDescription, color: .systemRed) }
                else { self.displayInfo([], message: error.localizedDescription, color: .systemRed) }
            }
        }
    }

    private func displaySQL(_ text: String, color: NSColor? = nil) {
        sql.string = text
        sql.textColor = color ?? Ink.dark
        if color == nil { highlightSQL(sql) }
        sql.setSelectedRange(NSRange(location: 0, length: 0))
        sql.scrollToBeginningOfDocument(nil)
        copyDDL.isEnabled = color == nil
    }

    private func displayInfo(_ fields: [(String, String)], message: String? = nil, color: NSColor = Ink.sub) {
        guard let relation, let profile = session?.profile else { return }
        func value(_ text: String, _ color: NSColor = Ink.dark) -> NSTextField {
            let field = NSTextField(wrappingLabelWithString: text)
            field.font = .systemFont(ofSize: 13)
            field.textColor = color
            field.isSelectable = true
            return field.flex()
        }
        let labelWidth = fields.reduce(CGFloat(72)) { width, field in
            let size = (field.0 as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 12.5)])
            return max(width, ceil(size.width) + 4)
        }
        func pair(_ key: String, _ text: String) -> NSView {
            let keyLabel = textLabel(key, 12.5, Ink.sub).width(labelWidth)
            keyLabel.alignment = .right
            let pair = row([keyLabel, value(text)], 11)
            pair.alignment = .firstBaseline
            return pair
        }

        let image = relation.view ? icon("square.on.square.fill", Ink.teal, 23) : icon("tablecells.fill", Ink.blue, 23)
        let name = value(relation.name)
        name.font = .systemFont(ofSize: 16, weight: .semibold)
        var views: [NSView] = [row([image.width(30), name], 9), line(), pair("连接", profile.displayName)]
        if (profile.kind == .postgres || profile.kind == .sqlServer) && !profile.database.isEmpty { views.append(pair("数据库", profile.database)) }
        views.append(pair(profile.kind == .postgres || profile.kind == .sqlServer ? "模式" : "数据库", relation.schema))
        let comment = fields.first(where: { $0.0 == "注释" })?.1 ?? relation.comment
        if !comment.isEmpty { views.append(pair("注释",comment)) }
        views.append(line())
        for (key, text) in fields where key != "注释" { views.append(pair(key, text)) }
        if let message { views.append(value(message, color)) }
        details.setViews(views, in: .top)
        infoScroll.contentView.scroll(to: .zero)
        infoScroll.reflectScrolledClipView(infoScroll.contentView)
    }
}
