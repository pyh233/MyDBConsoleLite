import AppKit

extension Console {
    func designTable(_ session:Session,_ table:Relation) {
        guard !table.view, sessions[session.profile.id] === session else { return }
        if let page = pages.first(where:{ $0.session === session && $0.designer?.table == table }) {
            activate(page)
            return
        }
        let page = Page(self,session,table.schema,"设计 · " + table.name)
        let designer = TableDesignPage(page,table)
        page.designer = designer
        page.view.fill(designer)
        add(page)
        designer.reload()
    }
}

/// Edits live in this tab. Moving a proposed change into the SQL editor does
/// not run it or discard the draft.
final class TableDesignPage: NSView, NSTextViewDelegate {
    private weak var page: Page?
    private(set) var table: Relation
    private let fields = DesignFields()
    private let grid = DataGrid()
    private let comment = NSTextView()
    private let preview = NSTextView()
    private let content = NSView()
    private let sections = NSSegmentedControl(labels:["字段","索引","外键","触发器","选项","注释","SQL 预览"],trackingMode:.selectOne,target:nil,action:nil)
    private let add = button("新增","plus.circle",Ink.green) {}
    private let insert = button("插入","arrow.left.circle",Ink.blue,tip:"在所选字段上方插入") {}
    private let remove = button("删除","minus.circle",.systemRed,tip:"从草稿中移除所选字段") {}
    private let openSQL = button("打开变更 SQL","square.and.pencil",Ink.blue,tip:"在查询中检查变更 SQL  ⌘S") {}
    private let modifyOptions = button("修改引擎与字符集", "gearshape", Ink.blue) {}
    private let addIndex = button("创建索引","plus.circle",Ink.green) {}
    private let note = textLabel("",12,Ink.sub).flex()
    private let commentPane = NSView()
    private let previewPane = NSView()
    private var original = [Field]()
    private var ddl = ""
    private var revision = 0
    private var ready = false
    private var detailJob: UUID?
    private var readOnly: Bool { page?.session.profile.readOnly ?? true }
    private var kind: DBKind { page?.session.profile.kind ?? .mysql }

    init(_ page:Page,_ table:Relation) {
        self.page = page
        self.table = table
        super.init(frame:.zero)
        sections.selectedSegment = 0
        sections.target = self
        sections.action = #selector(switchSection)
        sections.segmentStyle = .rounded
        sections.controlSize = .regular
        let caption = textLabel(table.schema + " / " + table.name,12.5,Ink.dark,.medium).flex()
        caption.toolTip = caption.stringValue
        add.handler = { [weak self] in self?.fields.add() }
        insert.handler = { [weak self] in self?.fields.insert() }
        remove.handler = { [weak self] in self?.fields.remove() }
        openSQL.handler = { [weak self] in self?.openPreview() }
        modifyOptions.handler = { [weak self] in
            guard let self, let p = self.page else { return }
            p.app.alterTableOptions(p.session, self.table)
        }
        addIndex.handler = { [weak self] in
            if let self, let p = self.page { p.app.createIndex(p.session,self.table) }
        }
        let reload = button("","arrow.clockwise",Ink.blue,tip:"重新读取表结构  ⌘R") { [weak self] in self?.reload() }
        let actions = row([add,insert,remove,addIndex,modifyOptions,caption,openSQL,reload],6,10)
        let commands = toolbarScroller(actions,height:40,minWidth:440)
        let tabStrip = NSView()
        tabStrip.addSubview(sections)
        sections.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([sections.centerXAnchor.constraint(equalTo:tabStrip.centerXAnchor),
            sections.centerYAnchor.constraint(equalTo:tabStrip.centerYAnchor)])
        let tabs = toolbarScroller(tabStrip,height:36,minWidth:427)
        fill(column([commands,line(),tabs,line(),content.flex(.vertical),line(),row([note],0,13).height(30).bg(Ink.gray)]))
        func scroller(_ text:NSTextView) -> NSScrollView {
            let scroll = NSScrollView()
            scroll.hasVerticalScroller = true
            scroll.autohidesScrollers = true
            text.isRichText = false
            text.font = .systemFont(ofSize:13)
            text.textContainerInset = .init(width:12,height:13)
            text.autoresizingMask = .width
            text.textContainer?.widthTracksTextView = true
            text.isAutomaticQuoteSubstitutionEnabled = false
            text.isAutomaticDashSubstitutionEnabled = false
            scroll.documentView = text
            return scroll
        }
        commentPane.fill(column([row([textLabel("表注释",13,Ink.dark,.semibold),space()],0,15).height(37).bg(Ink.nav),line(),scroller(comment).flex(.vertical)]))
        comment.delegate = self
        previewPane.fill(scroller(preview))
        preview.font = .monospacedSystemFont(ofSize:13,weight:.regular)
        preview.isEditable = false
        for view in [fields,grid,commentPane,previewPane] { content.fill(view) }
        fields.onChange = { [weak self] in self?.changed() }
        fields.onSelectionChange = { [weak self] in self?.updateTools() }
        switchSection()
    }
    required init?(coder:NSCoder) { fatalError("TableDesignPage is programmatic") }

    func reload() {
        guard let page, page.job == nil else { return }
        guard !page.dirty || ask("重新读取表结构？","当前表格设计中的草稿会被替换。",accept:"重新读取",destructive:true) else { return }
        window?.makeFirstResponder(nil)
        let k = kind, t = table
        sections.isEnabled = false
        content.isHidden = true
        ready = false
        updateTools()
        setHint("正在读取表结构…")
        page.work({ db -> Result<([Field],String,String),Error> in
            Result {
                let columns = try Catalog.fields(db,k,t)
                guard !columns.isEmpty else { throw DBError("无法读取字段，请确认表仍然存在且有访问权限。") }
                let ddl = try Catalog.ddl(db,k,t)
                let comment: String
                switch k {
                case .mysql:
                    let sql = "SELECT TABLE_COMMENT FROM information_schema.tables WHERE TABLE_SCHEMA=\(k.literal(t.schema)) AND TABLE_NAME=\(k.literal(t.name))"
                    comment = try db.run(sql,limit:1).rows.first?[0] ?? ""
                case .postgres:
                    comment = try db.run("SELECT pg_catalog.obj_description(\(k.literal(t.ref(k)))::regclass,'pg_class')",limit:1).rows.first?[0] ?? ""
                case .sqlServer: comment = t.comment
                case .sqlite: comment = ""
                }
                return (columns,ddl,comment)
            }
        }) { [weak self, weak page] response in
            guard let self, let page else { return }
            switch response {
            case .success(let (columns,ddl,comment)):
                self.original = columns
                self.ddl = ddl
                self.table.comment = comment
                self.comment.string = comment
                self.comment.isEditable = !self.readOnly && (k == .postgres || k == .mysql)
                self.fields.load(columns.map(DesignColumn.init),kind:k,readOnly:self.readOnly)
                self.revision += 1
                page.dirty = false
                page.app.renderTabs()
                page.setNote("表格设计  ·  \(columns.count) 个字段")
            case .failure(let error):
                guard !self.original.isEmpty else {
                    self.setHint(error.localizedDescription,error:true)
                    page.setNote("读取表结构失败，可按 ⌘R 重试")
                    return
                }
                page.setNote("刷新失败，保留了当前草稿  ·  " + error.localizedDescription)
            }
            self.ready = true
            self.content.isHidden = false
            self.sections.isEnabled = true
            self.switchSection()
        }
    }

    private func setHint(_ text:String,error:Bool = false) {
        note.stringValue = text
        note.toolTip = text
        note.textColor = error ? .systemRed : Ink.sub
    }
    private func updateTools() {
        let section = sections.selectedSegment
        let writable = ready && !readOnly
        for control in [add,insert,remove] { control.isHidden = section != 0 || readOnly }
        insert.isHidden = insert.isHidden || kind != .mysql
        add.isEnabled = writable
        insert.isEnabled = writable && fields.hasSelection
        remove.isEnabled = insert.isEnabled
        modifyOptions.isHidden = section != 4 || readOnly || kind != .mysql
        modifyOptions.isEnabled = writable
        addIndex.isHidden = section != 1 || readOnly
        openSQL.isHidden = readOnly
        openSQL.isEnabled = writable && page?.dirty == true
    }
    func textDidChange(_ notification:Notification) { changed() }
    private func changed() {
        guard ready, let page else { return }
        revision += 1
        let changed = comment.string != table.comment || fields.columns != original.map(DesignColumn.init)
        if page.dirty != changed { page.dirty = changed; page.app.renderTabs() }
        setHint(changed ? "草稿未执行  ·  切换到「SQL 预览」检查变更，⌘S 在查询中打开" : "暂无待执行的变更")
        updateTools()
    }

    func cancelDetails() {
        if let job = detailJob {
            detailRequest = UUID()
            page?.session.cancel(job)
            detailJob = nil
        }
    }

    @objc private func switchSection() {
        window?.makeFirstResponder(nil)
        let section = sections.selectedSegment
        fields.isHidden = section != 0
        grid.isHidden = !(1...4).contains(section)
        commentPane.isHidden = section != 5
        previewPane.isHidden = section != 6
        updateTools()
        guard let page, ready else { return }
        cancelDetails()
        switch section {
        case 0:
            setHint(readOnly ? "只读连接  ·  \(original.count) 个字段" :
                (kind == .mysql ? "双击修改字段，选中行可插入或删除  ·  变更需在 SQL 查询中执行" : "支持追加字段、重命名和删除  ·  变更需在 SQL 查询中执行"))
        case 5:
            setHint(kind == .sqlServer ? "SQL Server 扩展属性 · 只读" : kind == .sqlite ? "SQLite 不支持表注释" : readOnly ? "只读连接" : "修改表注释后可在「SQL 预览」查看变更")
        case 6:
            do {
                let sql = try changes()
                preview.string = sql.isEmpty ? ddl : sql
                highlightSQL(preview)
                setHint(sql.isEmpty ? "当前建表定义  ·  暂无待执行的变更" : "仅预览变更  ·  请在查询中确认并运行，删除字段会丢失该列数据")
            } catch {
                preview.string = error.localizedDescription
                preview.textColor = .systemRed
                setHint("请先修正设计中的问题",error:true)
            }
            preview.scrollToBeginningOfDocument(nil)
        default:
            let k = kind, t = table
            grid.display(QueryResult(message:"正在读取…"))
            setHint("读取数据库中的定义…")
            let id = UUID()
            detailRequest = id
            detailJob = page.session.submit({ try DesignDetails.load($0,k,t,section) }) { [weak self] result in
                guard let self, self.detailRequest == id, self.sections.selectedSegment == section else { return }
                self.detailJob = nil
                switch result {
                case .success(let data):
                    self.grid.sqlColumn = data.columns.firstIndex(of:"SQL")
                    self.grid.display(data)
                    self.setHint("数据库中的当前定义  ·  共 \(data.rows.count) 项")
                case .failure(let error):
                    self.grid.display(QueryResult(message:"读取失败"))
                    self.setHint(error.localizedDescription,error:true)
                }
            }
        }
    }
    private var detailRequest = UUID()

    private func changes() throws -> String {
        try DesignSQL.changes(kind,table:table,original:original,columns:fields.columns,ddl:ddl,comment:comment.string)
    }
    func openPreview() {
        guard let page, ready, !readOnly else { return }
        window?.makeFirstResponder(nil)
        do {
            let sql = try changes()
            guard !sql.isEmpty else { setHint("暂无待执行的变更"); return }
            let version = revision
            let expected = kind == .sqlServer ? [sql] : splitSQL(sql, dialect: kind)
            let query = page.app.launch(page.session,table.schema,sql:sql,title:"变更 · " + table.name)
            query.setNote("检查变更后按 ⇧⌘ Return 运行全部  ·  此操作将修改表结构")
            query.afterExecution = { [weak self, weak query] statements in
                guard let self, let source = self.page, self.revision == version,
                      query?.schema == self.table.schema, statements == expected else { return }
                source.dirty = false
                self.reload()
                query?.afterExecution = nil
            }
        } catch {
            setHint(error.localizedDescription,error:true)
            sections.selectedSegment = 6
            switchSection()
        }
    }
}
