import AppKit

final class Page: NSObject {
    unowned let app: Console
    private(set) var session: Session
    var schema: String
    var name: String
    var tabItem: (active: Bool, name: String, dirty: Bool, view: NSView, divider: NSView)?
    var savedID: String?
    var file: URL?
    var table: Relation?
    var awaitingRefresh = false
    var parkedTable: (sql: String, more: Bool)?
    var designer: TableDesignPage?
    var designButton: Button?
    var afterExecution: (([String]) -> Void)?
    var listedRelations = [Relation]()
    var selectedRelation: Relation? {
        if let table { return awaitingRefresh ? nil : table }
        guard let i = grid.selectedRows.first, listedRelations.indices.contains(i) else { return nil }
        return listedRelations[i]
    }
    let view = NSView()
    let grid = DataGrid()
    lazy var mode = NSSegmentedControl(labels:["数据","结构","索引","DDL"],trackingMode:.selectOne,target:nil,action:nil)
    lazy var filter = input("输入 WHERE 条件，回车筛选")
    var pageNumber = 0
    lazy var sizePicker = popup(["100","250","500","1000"])
    lazy var countLabel = textLabel("",12,Ink.sub)
    var fields = [Field]()
    var sortColumn:String?
    var ascending = true
    var result = QueryResult()
    var job:UUID?
    var fieldRequest: UUID?
    var fieldJob: UUID?
    var editor: SQLEditor?
    var dirty = false
    var note = "就绪"
    var queryResults = [QueryResult]()
    var lastViewed = ProcessInfo.processInfo.systemUptime
    var cachedBytes: Int {
        editor == nil ? result.estimatedBytes : queryResults.reduce(0) { $0 + $1.estimatedBytes }
    }
    var lastSQL = ""
    var lastDuration = ""
    lazy var editorSplit = NSSplitView()
    lazy var picker = popup([])
    lazy var results = popup(["结果"])
    lazy var feedback = textLabel("",12,Ink.sub).flex()
    lazy var message = NSTextView()
    lazy var msgScroll = NSScrollView()
    let stopButton = button("","stop.fill",.systemRed,tip:"停止运行") {}
    lazy var runButton = button("运行","play.fill",Ink.green,tip:"执行选中内容或当前语句  ⌘↩") {}
    let progress = NSProgressIndicator()
    lazy var limit = popup(["500 行","1000 行","5000 行","10000 行"])
    var category:Category?
    init(_ app:Console,_ session:Session,_ schema:String,_ name:String) {
        self.app = app; self.session = session; self.schema = schema; self.name = name
        super.init()
    }
    func setNote(_ text:String) {
        note = text
        if app.mainPage === self { app.status.stringValue = text; app.status.toolTip = text }
    }
    func work<T>(_ action:@escaping (SQLConnection) throws -> T, done:@escaping (T)->Void) {
        guard job == nil else { NSSound.beep(); return }
        app.root(session.profile.id)?.operation = UUID()
        setNote("正在执行…")
        progress.startAnimation(nil)
        if editor != nil { runButton.isEnabled = false }
        stopButton.isEnabled = true
        let start = Date()
        job = session.submit(action) { [weak self] response in
            guard let self else { return }
            self.job = nil
            self.lastDuration = String(format:"%.3f 秒", Date().timeIntervalSince(start))
            self.progress.stopAnimation(nil)
            if self.editor != nil { self.runButton.isEnabled = true }
            self.stopButton.isEnabled = false
            switch response {
            case .success(let v): self.setNote("完成  ·  " + self.lastDuration); done(v)
            case .failure(let e):
                self.setNote("执行失败  ·  " + e.localizedDescription)
                if self.editor != nil {
                    self.clearQuery(e.localizedDescription, error: true)
                    self.feedback.stringValue = self.lastDuration
                } else { warn(e.localizedDescription) }
            }
        }
    }
    func stop() {
        cancelFields()
        designer?.cancelDetails()
        if let job { session.cancel(job); setNote("正在取消…") }
    }
    func rebind(_ replacement: Session) {
        guard replacement.profile.id == session.profile.id, job == nil else { return }
        cancelFields()
        session = replacement
        afterExecution = nil
        let notice = "已重新连接，旧事务不会恢复。请确认目标后手动执行或刷新。"
        if editor != nil {
            clearQuery(notice)
        } else if table != nil { resetTable(notice) }
        setNote(notice)
    }
    func refresh() {
        if let designer { designer.reload() }
        else if let table {
            loadTable()
            if self === app.current { app.inspect(session,table,force:true) }
        }
        else if editor != nil || category == .tables || category == .views {
            if let n = app.schemaNode(session.profile.id,schema) {
                app.load(n,force:true) { [weak self] in self?.setNote("已刷新数据库对象") }
            } else if let r = app.root(session.profile.id) { app.refreshRoot(r) }
        }
        else { app.browseAgain(self) }
    }
    func makeEditor(_ sql:String) {
        let ed = SQLEditor(); editor = ed; ed.dialect = session.profile.kind; ed.text = sql
        ed.relations = { [weak self] in
            guard let self else { return [] }
            return self.app.schemaNode(self.session.profile.id,self.schema)?.relations ?? []
        }
        ed.lookup = { [weak self] sql, qualifier, reply in self?.requestFields(sql, qualifier:qualifier, reply:reply) }
        ed.onRun = { [weak self] all in self?.run(all) }
        ed.onChange = { [weak self] in
            self?.cancelFields()
            guard let self, !self.dirty else { return }
            self.dirty = true; self.app.renderTabs()
        }
        let profile = session.profile
        let dbs = app.root(profile.id)?.children.map{$0.title} ?? []
        picker.addItems(withTitles:dbs.isEmpty ? [schema.isEmpty ? "选择数据库":schema]:dbs)
        picker.selectItem(withTitle:schema); picker.target = self; picker.action = #selector(changeSchema)
        let connection = textLabel(profile.displayName,12,profile.environmentColor ?? Ink.dark,.medium)
        connection.setContentCompressionResistancePriority(.init(240),for:.horizontal)
        connection.toolTip = profile.detail
        if profile.kind == .sqlServer {
            picker.toolTip = "此处选择导航模式。SQL Server 查询请用 [模式].[对象] 指定目标，未限定名称使用账户默认模式。"
            runButton.toolTip = "执行选中文本，未选择时执行整个 T-SQL 批次"
        }
        connection.widthAnchor.constraint(lessThanOrEqualToConstant:135).isActive = true
        let runAll = button("全部","forward.fill",Ink.green,tip:"运行全部  ⇧⌘↩"){ [weak self] in self?.run(true) }
        let explain = button("解释","list.bullet.indent",Ink.blue,tip:"查看执行计划"){[weak self] in self?.run(false,explain:true)}
        if profile.kind == .sqlServer {
            explain.isEnabled = false
            explain.toolTip = "SQL Server 暂不支持图形执行计划"
        }
        let format = button("格式化","text.alignleft",Ink.blue){ [weak ed] in ed?.formatSQL() }
        if profile.kind == .sqlServer {
            ed.canFormat = false
            format.isEnabled = false
            format.toolTip = "暂不支持 T-SQL 批次格式化"
        }
        let tx = button("事务","arrow.triangle.2.circlepath",Ink.teal,tip:"同一连接的标签页共享事务"){ [weak self] in self?.transaction() }
        runButton.handler = { [weak self] in self?.run(false) }
        stopButton.handler = { [weak self] in self?.stop() }; stopButton.isEnabled = false
        limit.selectItem(at:1); limit.toolTip = "每个结果集的最大显示行数"
        let actions = row([icon(profile.readOnly ? "lock.fill":"server.rack",Ink.blue,13).width(18),connection,picker.width(116),separator(),runButton,runAll,stopButton,separator(),explain,format,tx,space(),limit.width(94)],5,12)
        let bar = toolbarScroller(actions, height:41, minWidth:672,
            buttons:[runButton,runAll,explain,format,tx]) { [weak connection,weak actions] small in
            connection?.isHidden = small
            actions?.spacing = small ? 2 : 5
        }
        let pane = NSView()
        pane.addSubview(grid); grid.translatesAutoresizingMaskIntoConstraints = false
        grid.leadingAnchor.constraint(equalTo:pane.leadingAnchor).isActive = true
        grid.trailingAnchor.constraint(equalTo:pane.trailingAnchor).isActive = true
        grid.topAnchor.constraint(equalTo:pane.topAnchor).isActive = true
        grid.bottomAnchor.constraint(equalTo:pane.bottomAnchor).isActive = true
        message.isEditable = false; message.isSelectable = true; message.font = .monospacedSystemFont(ofSize:13,weight:.regular)
        message.textContainerInset = NSSize(width:15,height:15)
        message.autoresizingMask = [.width]; message.isVerticallyResizable = true
        msgScroll.documentView = message; msgScroll.hasVerticalScroller = true
        pane.fill(msgScroll)
        progress.style = .spinning; progress.controlSize = .small; progress.isDisplayedWhenStopped = false
        results.target = self; results.action = #selector(changeResult)
        let export = button("导出结果","square.and.arrow.up",Ink.blue){ [weak self] in self?.app.export() }
        let copy = button("","doc.on.doc",tip:"复制结果（包含列名）"){ [weak self] in self?.grid.copyRows(includeHeaders:true,allIfEmpty:true) }
        let find = button("", "magnifyingglass", tip:"查找当前结果  ⇧⌘F"){ [weak self] in self?.grid.find() }
        let resultbar = row([icon("tablecells",Ink.blue,14),results.width(100),separator(),progress.width(16).height(16),feedback,find,copy,export],6,12).height(36).bg(Ink.gray)
        let bottom = column([resultbar,line(),pane.flex(.vertical)])
        editorSplit.dividerStyle = .thin; editorSplit.isVertical = false
        ed.frame = NSRect(x:0,y:0,width:800,height:210)
        bottom.frame = NSRect(x:0,y:211,width:800,height:320)
        editorSplit.addArrangedSubview(ed); editorSplit.addArrangedSubview(bottom)
        editorSplit.setHoldingPriority(.defaultHigh,forSubviewAt:0)
        editorSplit.setHoldingPriority(.defaultLow,forSubviewAt:1)
        ed.heightAnchor.constraint(greaterThanOrEqualToConstant:90).isActive = true
        bottom.heightAnchor.constraint(greaterThanOrEqualToConstant:100).isActive = true
        view.bg(Ink.line)
        for child in [bar,editorSplit] {
            view.addSubview(child); child.translatesAutoresizingMaskIntoConstraints = false
            child.leadingAnchor.constraint(equalTo:view.leadingAnchor).isActive = true
            child.trailingAnchor.constraint(equalTo:view.trailingAnchor).isActive = true
        }
        bar.topAnchor.constraint(equalTo:view.topAnchor).isActive = true
        editorSplit.topAnchor.constraint(equalTo:bar.bottomAnchor,constant:1).isActive = true
        editorSplit.bottomAnchor.constraint(equalTo:view.bottomAnchor).isActive = true
        showMessage(profile.kind == .sqlServer
            ? "T-SQL 按选区执行，未选择时运行整个批次，显示首个结果集。请使用 [模式].[对象] 指定目标。"
            : "按 ⌘ Return 运行当前语句或选中内容，按 ⇧ ⌘ Return 运行全部。")
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.view.window?.contentView?.layoutSubtreeIfNeeded()
            self.editorSplit.setPosition(max(125,min(238,self.view.bounds.height*0.37)),ofDividerAt:0)
        }
    }
    @objc func changeSchema() {
        guard job == nil else { picker.selectItem(withTitle:schema); return }
        cancelFields()
        schema = picker.titleOfSelectedItem ?? schema
        if let node = app.schemaNode(session.profile.id,schema) {
            app.focusNode(node)
        }
        app.activate(self)
        clearQuery("已切换到 \(schema)，请重新执行查询。")
    }
    func transaction() {
        let menu = NSMenu()
        menu.addItem(withTitle:"当前连接的所有标签页共享事务",action:nil,keyEquivalent:"")
        menu.split()
        let begin = session.profile.kind == .sqlServer ? "BEGIN TRANSACTION" : "BEGIN"
        let original = session
        for (title,sql) in [("开始事务",begin),("提交","COMMIT"),("回滚","ROLLBACK")] {
            menu.option(title) { [weak self] in
                guard let self, ask(title + "？","连接「\(self.session.profile.displayName)」的所有标签页共享同一个数据库会话。",accept:title) else { return }
                guard self.session === original, self.app.pages.contains(self) else { return }
                self.execute([sql])
            }
        }
        menu.popUp(positioning:nil,at:NSEvent.mouseLocation,in:nil)
    }
    func run(_ all:Bool, explain:Bool = false) {
        guard let ed = editor, job == nil else { return }
        let tSQL = session.profile.kind == .sqlServer
        let text = all ? ed.text : ed.selectedSQL(batch: tSQL)
        if tSQL && text.range(of: #"(?im)^[ \t]*GO(?:[ \t]+\d+)?[ \t]*(?:--[^\r\n]*)?\r?$"#, options: .regularExpression) != nil {
            warn("请分批选中并执行 T-SQL，排除单独一行的 GO。"); return
        }
        var statements = tSQL ? (text.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty ? [] : [text]) : splitSQL(text, dialect: session.profile.kind)
        if statements.isEmpty {
            clearQuery("没有可运行的 SQL")
            return
        }
        if explain {
            guard !tSQL else { warn("SQL Server 暂不支持解释 SQL。"); return }
            guard statements.count == 1 else { warn("请只选择一条查询。"); return }
            statements[0] = (session.profile.kind == .sqlite ? "EXPLAIN QUERY PLAN ":"EXPLAIN ") + statements[0]
        }
        let original = session, destination = schema
        if statements.contains(where: { $0.range(of:#"(?i)\b(CREATE|DROP|TRUNCATE|DELETE|UPDATE|ALTER|REPLACE|INSERT|MERGE|EXEC|EXECUTE|CALL|GRANT|REVOKE|INTO|COPY|RENAME)\b"#,options:.regularExpression) != nil }) {
            guard ask("运行可能更改数据或结构的 SQL？",session.profile.location(schema) + (tSQL ? "    整个选定批次\n\n" : "    共 \(statements.count) 条语句\n\n") + String(text.prefix(440)),accept:"运行",destructive:true) else { return }
        }
        guard original === session, destination == schema, app.pages.contains(self) else { return }
        execute(statements)
    }
    func execute(_ statements:[String]) {
        cancelFields()
        let k = session.profile.kind, ns = schema, s = session
        let maxRows = [500,1000,5000,10000][max(0,limit.indexOfSelectedItem)]
        clearQuery("正在运行…")
        lastSQL = statements.joined(separator:";\n")
        if lastSQL.utf8.count <= 100_000 {
            if app.history.count >= 100 { app.history.removeLast() }
            app.history.insert((Date().formatted(date:.omitted,time:.standard),s.profile.id,ns,lastSQL),at:0)
            for page in app.pages where page.category == .history && page.session === s {
                app.browseAgain(page)
            }
        }
        feedback.stringValue = "正在运行…"
        work({ db -> [QueryResult] in
            let rollback = statements.count == 1 && statements[0].trimmingCharacters(in:.whitespacesAndNewlines).uppercased().hasPrefix("ROLLBACK")
            if !rollback { try Catalog.use(db,k,ns) }
            var list = [QueryResult]()
            var total = 0
            for (i,sql) in statements.enumerated() {
                try s.ensureRunning()
                do {
                    let r = try db.run(sql,limit:maxRows)
                    let weight = r.estimatedBytes
                    total += weight
                    if total > 40_000_000 || list.count >= 30 { list.removeAll(); total = weight }
                    list.append(r)
                } catch {
                    if statements.count == 1 { throw error }
                    throw DBError("第 \(i+1) 条语句执行失败，前 \(i) 条已执行。\n\(error.localizedDescription)\n\n\(sql.prefix(800))")
                }
            }
            return list
        }) { [weak self] all in
            guard let self else { return }
            self.afterExecution?(statements)
            self.queryResults = all
            self.results.removeAllItems()
            self.results.addItems(withTitles:all.indices.map { "结果 \(statements.count-all.count+$0+1)" })
            self.results.selectItem(at:all.count-1); self.changeResult()
            self.app.trimTableCache()
            if self.lastSQL.range(of:#"(?i)\b(CREATE|DROP|ALTER)\s+(SCHEMA|DATABASE)\b"#,options:.regularExpression) != nil, let root = self.app.root(s.profile.id) {
                self.app.refreshRoot(root)
            } else if self.lastSQL.range(of:#"(?i)\b(CREATE|DROP|ALTER|RENAME)\b"#,options:.regularExpression) != nil,
               let node = self.app.schemaNode(s.profile.id,ns) { self.app.load(node,force:true) }
        }
    }
    private func clearQuery(_ notice: String, error: Bool = false) {
        queryResults.removeAll()
        result = QueryResult()
        lastSQL = ""
        feedback.stringValue = ""
        results.removeAllItems()
        results.addItem(withTitle: error ? "错误" : "结果")
        showMessage(notice, error: error)
        if !error { setNote(notice) }
    }

    func showMessage(_ text:String,error:Bool = false) {
        // A hidden grid can still receive the result toolbar's Copy action.
        grid.clearRows()
        grid.isHidden = true; msgScroll.isHidden = false
        message.string = text; message.textColor = error ? .systemRed:Ink.sub
        message.scrollToBeginningOfDocument(nil)
    }
    @objc func changeResult() {
        let index = results.indexOfSelectedItem
        guard queryResults.indices.contains(index) else { return }
        result = queryResults[index]
        if result.columns.isEmpty {
            showMessage("执行成功，影响 \(result.affected) 行。\n" + result.message)
        } else {
            grid.isHidden = false; msgScroll.isHidden = true; grid.display(result)
        }
        let text = result.columns.isEmpty ? "影响 \(result.affected) 行" : "\(result.rows.count) 行" + (result.truncated ? "（已截断）":"")
        feedback.stringValue = text + "    ·    " + lastDuration + "    " + result.message
        setNote("执行成功    ·    " + text + "    ·    " + lastDuration)
    }
}
