import AppKit

final class Console: NSObject, NSWindowDelegate {
    let window = NSWindow(contentRect:NSRect(x:0,y:0,width:1280,height:800), styleMask:[.titled,.resizable,.closable,.miniaturizable],backing:.buffered,defer:false)
    let tree = Tree()
    let search = NSSearchField()
    let tabs = NSStackView()
    let tabScroll = NSScrollView()
    let body = NSView()
    let status = textLabel("就绪",12,Ink.sub).flex()
    let statusSide = textLabel("",11.5,Ink.sub)
    let activeLabel = textLabel("未连接",12,Ink.sub).flex()
    let indicator = icon("circle.fill", Ink.sub,8).width(12)
    let split = WorkspaceSplit()
    let inspector = Inspector()
    let inspectButton = button("查看","sidebar.right",Ink.sub,big:true,tip:"显示或隐藏查看面板  ⌥⌘I") {}
    private var inspectSession: Session?
    private var inspectRelation: Relation?
    #if TESTING
    private var inspectorEnabled = true
    #else
    private var inspectorEnabled = !UserDefaults.standard.bool(forKey:"hideInspector")
    #endif
    var fieldCompletion = true
    var profiles: [Profile] = Store.read("profiles.json",[])
    var saved: [SavedSQL] = Store.read("queries.json",[])
    var history: [(String,String,String,String)] = []
    var roots = [Node]()
    var sessions = [String:Session]()
    var pages = [Page]()
    var mainPage: Page?
    var floating = [Page:NSWindow]()
    var selected: Node?
    var serialNumber = 0
    var demoOnOpen = false
    var startup: (() -> Void)?
    override init() {
        super.init()
        window.title = "MyDBConsole Lite"
        window.isReleasedWhenClosed = false
        window.minSize = NSSize(width:990,height:620)
        window.delegate = self
        window.appearance = NSAppearance(named:.aqua)
        window.titlebarAppearsTransparent = true
        window.backgroundColor = Ink.gray
        window.isMovableByWindowBackground = false
        if let screen = NSScreen.main {
            let size = screen.visibleFrame.size
            window.setContentSize(NSSize(width:min(1380,size.width * 0.93),height:min(870,size.height * 0.87)))
        }
        window.center()
        #if !TESTING
        window.setFrameAutosaveName("ConsoleWindow")
        #endif
        if !FileManager.default.fileExists(atPath: Store.base.appendingPathComponent("profiles.json").path) {
            do {
                let demo = try Store.demo()
                profiles = [demo]
                saved = [SavedSQL(profile:demo.id,schema:"main",name:"订单明细",sql:Store.sampleSQL)]
                persist()
            } catch { warn(error.localizedDescription,"无法创建示例数据库") }
        }
        roots = profiles.map { Node($0) }
        let nav = sidebar()
        let plus = button("","plus",tip:"新建查询  ⌘T"){[weak self] in self?.newQuery()}
        let list = button("","chevron.down",tip:"所有标签页"){[weak self] in self?.pageList()}
        tabScroll.drawsBackground = false
        tabScroll.documentView = tabs
        tabScroll.contentView.postsFrameChangedNotifications = true
        NotificationCenter.default.addObserver(self,selector:#selector(revealActiveTab(_:)),name:NSView.frameDidChangeNotification,object:tabScroll.contentView)
        tabScroll.horizontalScrollElasticity = .none; tabScroll.verticalScrollElasticity = .none
        tabs.orientation = .horizontal; tabs.spacing = 0; tabs.alignment = .height
        let strip = row([tabScroll.flex(),plus,list,NSView().width(4)],3).height(36).bg(Ink.tab)
        tabScroll.height(36)
        let work = NSView().bg(Ink.line)
        body.bg(.white)
        for panel in [strip, body] {
            work.addSubview(panel); panel.translatesAutoresizingMaskIntoConstraints = false
            panel.leadingAnchor.constraint(equalTo:work.leadingAnchor).isActive = true
            panel.trailingAnchor.constraint(equalTo:work.trailingAnchor).isActive = true
        }
        strip.topAnchor.constraint(equalTo:work.topAnchor).isActive = true
        body.topAnchor.constraint(equalTo:strip.bottomAnchor,constant:1).isActive = true
        body.bottomAnchor.constraint(equalTo:work.bottomAnchor).isActive = true
        split.install(nav, work)
        split.fitSidebar = { [weak self] in self?.tree.fittingSidebarWidth ?? 236 }
        inspector.onClose = { [weak self] in self?.showInspector(false) }
        inspectButton.handler = { [weak self] in self?.toggleInspector() }
        statusSide.widthAnchor.constraint(lessThanOrEqualToConstant:320).isActive = true
        let foot = row([indicator,activeLabel.width(201),separator(14),status, statusSide],8,12).height(27).bg(Ink.gray)
        let parent = NSView().bg(Ink.line)
        window.contentView = parent
        let top = toolbar()
        for panel in [top, split, foot] {
            parent.addSubview(panel)
            panel.translatesAutoresizingMaskIntoConstraints = false
            panel.leadingAnchor.constraint(equalTo:parent.leadingAnchor).isActive = true
            panel.trailingAnchor.constraint(equalTo:parent.trailingAnchor).isActive = true
        }
        top.topAnchor.constraint(equalTo:parent.topAnchor).isActive = true
        split.topAnchor.constraint(equalTo:top.bottomAnchor,constant:1).isActive = true
        split.bottomAnchor.constraint(equalTo:foot.topAnchor,constant:-1).isActive = true
        foot.bottomAnchor.constraint(equalTo:parent.bottomAnchor).isActive = true
        window.contentView?.layoutSubtreeIfNeeded()

        tree.reloadData(); activate(nil)
    }
    func show() {
        window.makeKeyAndOrderFront(nil)
        window.contentView?.layoutSubtreeIfNeeded()
        NSApp.activate(ignoringOtherApps:true)
        if let root = roots.first, profiles.count == 1, root.profile.id == "demo", root.profile.kind == .sqlite,
           root.profile.database == Store.base.appendingPathComponent("demo.sqlite").path {
            demoOnOpen = true
            connect(root,password:"")
        }
    }
    func persist() { Store.save(profiles,"profiles.json"); Store.save(saved,"queries.json") }
    func toolbar() -> NSView {
        let bar = row([],4,12).height(62).bg(Ink.gray)
        func tool(_ title:String,_ image:String,_ color:NSColor,_ tip:String,_ action:@escaping (Console)->Void) {
            bar.addArrangedSubview(button(title,image,color,big:true,tip:tip) { [weak self] in if let self { action(self) } })
        }
        func divide() { bar.addArrangedSubview(NSView().width(5)); bar.addArrangedSubview(separator(36)); bar.addArrangedSubview(NSView().width(5)) }
        tool("连接","plus.circle",Ink.green,"新建连接  ⌘N") { $0.settings(nil) }
        tool("新建查询","square.and.pencil",Ink.blue,"新建查询  ⌘T") { $0.newQuery() }
        tool("打开","folder.fill",Ink.amber,"打开 SQL 文件  ⌘O") { $0.openSQL() }
        tool("保存","square.and.arrow.down",Ink.blue,"保存查询  ⌘S") { $0.saveQuery() }
        divide()
        tool("表","tablecells.fill",Ink.blue,"浏览表") { $0.browse(.tables) }
        tool("视图","square.on.square.fill",Ink.teal,"浏览视图") { $0.browse(.views) }
        tool("查询","doc.text.magnifyingglass",.systemIndigo,"已保存的查询") { $0.browse(.queries) }
        divide()
        tool("新建表","plus.rectangle.on.rectangle",Ink.green,"新建表并预览 SQL") { $0.design() }
        tool("导入","square.and.arrow.down",Ink.teal,"导入 CSV 或 SQL 文件") { $0.importFile() }
        tool("导出","square.and.arrow.up",Ink.blue,"导出当前结果") { $0.export() }
        tool("刷新","arrow.clockwise",Ink.blue,"刷新当前对象  ⌘R") { $0.refresh() }
        bar.addArrangedSubview(space())
        tool("历史记录","clock.arrow.circlepath",Ink.sub,"本次会话的 SQL 历史") { $0.showHistory() }
        bar.addArrangedSubview(inspectButton)
        return bar
    }
    func toggleInspector() { showInspector(!split.isInspectorVisible) }
    func showInspector(_ show:Bool, ddl:Bool? = nil) {
        inspectorEnabled = show
        #if !TESTING
        UserDefaults.standard.set(!show,forKey:"hideInspector")
        #endif
        if let ddl { inspector.showDDL(ddl) }
        displayInspector(show)
    }
    func inspect(_ session:Session?, _ relation:Relation?, force:Bool = false) {
        inspectSession = relation == nil ? nil : session
        inspectRelation = relation
        displayInspector(inspectorEnabled && relation != nil,force:force)
    }
    private func displayInspector(_ show:Bool, force:Bool = false) {
        if show != split.isInspectorVisible {
            split.setInspector(inspector,visible:show)
            inspectButton.image = symbol("sidebar.right",show ? Ink.blue:Ink.sub,21)
            inspectButton.toolTip = (show ? "隐藏" : "显示") + "查看面板  ⌥⌘I"
            inspectButton.needsDisplay = true
            if !show { inspector.clear() }
        }
        if show { inspector.inspect(inspectSession,inspectRelation,force:force) }
    }
    func forgetInspector(_ session:Session) {
        if inspectSession === session { inspect(current?.session,current?.selectedRelation) }
    }
    func refresh() {
        if let current { current.refresh() }
        else if let node = selected, let root = root(node.profile.id) { refreshRoot(root) }
    }
    func activate(_ page:Page?) {
        page?.lastViewed = ProcessInfo.processInfo.systemUptime
        if let page, let child = floating[page] {
            updateFloatingTitle(page, child)
            child.makeKeyAndOrderFront(nil)
            return
        }
        if let page, !pages.contains(page) { return }
        if let active = NSApp.mainWindow, floating.values.contains(active) {
            window.makeKeyAndOrderFront(nil)
        }
        let previous = mainPage
        body.subviews.forEach{$0.removeFromSuperview()}
        if let previous, previous !== page, floating[previous] == nil, pages.contains(previous) {
            previous.cancelFields()
            previous.grid.parkViewport()
        }
        mainPage = page
        if let page {
            page.restoreTable()
            body.fill(page.view)
            page.grid.restoreViewport()
            let p = page.session.profile
            activeLabel.stringValue = p.location(page.schema) + (p.readOnly ? " · 只读" : "")
            activeLabel.textColor = p.environmentColor ?? Ink.dark
            activeLabel.toolTip = activeLabel.stringValue + "\n" + p.detail
            status.stringValue = page.note
            statusSide.stringValue = p.kind.rawValue + "    " + (page.table?.name ?? page.designer?.table.name ?? page.category?.rawValue ?? "SQL")
            statusSide.toolTip = statusSide.stringValue
            indicator.image = symbol("circle.fill",p.environmentColor ?? Ink.green,8)
            if let node = schemaNode(p.id,page.schema) { selected = node }
        } else {
            let panel = column([icon("cylinder.split.1x2",Ink.blue,46).height(61),textLabel("MyDBConsole Lite",23,Ink.dark,.semibold),textLabel("从左侧选择连接，或新建一个数据库连接",13,Ink.sub),row([space(),button("新建连接","plus.circle.fill",Ink.blue){[weak self] in self?.settings(nil)},space()]).height(38)],10)
            for case let t as NSTextField in panel.arrangedSubviews { t.alignment = .center }
            body.addSubview(panel); panel.translatesAutoresizingMaskIntoConstraints = false
            panel.centerXAnchor.constraint(equalTo:body.centerXAnchor).isActive = true
            panel.centerYAnchor.constraint(equalTo:body.centerYAnchor).isActive = true
            activeLabel.stringValue = "MyDBConsole Lite"
            activeLabel.textColor = Ink.dark
            activeLabel.toolTip = nil
            indicator.image = symbol("circle.fill",Ink.sub,8)
            status.stringValue = "就绪"; statusSide.stringValue = ""
        }
        inspect(page?.session,page?.selectedRelation)
        trimTableCache()
        renderTabs()
    }
    // A soft budget for retained results, not a cap on process memory. Only
    // inactive table data is reconstructible. Never rerun arbitrary SQL here.
    func trimTableCache() {
        let budget = 96 * 1024 * 1024
        var excess = pages.reduce(0) { $0 + $1.cachedBytes } - budget
        let inactive = pages.filter { $0 !== mainPage && floating[$0] == nil && $0.table != nil }
            .sorted { $0.lastViewed < $1.lastViewed }
        for page in inactive.dropLast(2) where page.parkedTable == nil { page.parkTable() }
        guard excess > 0 else { return }
        for page in inactive {
            excess -= page.releaseTableRows()
            if excess <= 0 { break }
        }
    }
    func renderTabs() {
        var desired = [NSView]()
        var chosen:NSView?
        for (page,child) in floating { updateFloatingTitle(page,child) }
        for page in mainPages {
            let isActive = page === mainPage
            let name = (page.dirty ? "• " : "") + page.session.profile.environmentPrefix + String(page.name.prefix(22))
            if let item = page.tabItem, item.active == isActive, item.name == page.name, item.dirty == page.dirty {
                desired.append(contentsOf: [item.view,item.divider])
                if isActive { chosen = item.view }
                continue
            }
            let title = button(name,page.designer != nil ? "square.and.pencil" : page.table == nil ? "doc.text":"tablecells",page.session.profile.environmentColor ?? (isActive ? Ink.blue:Ink.sub),tip:page.session.profile.location(page.schema) + " / " + page.name) { [weak self, weak page] in self?.activate(page) }
            let close = button("","xmark",Ink.sub,tip:"关闭  ⌘W") { [weak self,weak page] in if let page { self?.remove(page) } }
            close.image = symbol("xmark",Ink.sub,10)
            let tab = column([NSView().height(2).bg(isActive ? page.session.profile.environmentColor ?? Ink.blue : .clear),row([title,close],2,5).height(34)]).bg(isActive ? .white : Ink.tab)
            let menu = TabContextMenu(self,page)
            tab.menu = menu
            title.menu = menu
            close.menu = menu
            tab.arrangedSubviews.forEach { $0.menu = menu }
            let divider = separator(36)
            page.tabItem = (isActive, page.name, page.dirty, tab, divider)
            desired.append(contentsOf: [tab,divider])
            if isActive { chosen = tab }
        }
        // Existing tabs keep their relative order, even when one leaves for a
        // separate window. Avoid rebuilding all controls on every activation.
        let old = Set(tabs.arrangedSubviews)
        let next = Set(desired)
        for view in old.subtracting(next) {
            tabs.removeArrangedSubview(view)
            view.removeFromSuperview()
        }
        for (index, view) in desired.enumerated() where !old.contains(view) {
            tabs.insertArrangedSubview(view, at:index)
        }
        tabs.setFrameSize(NSSize(width:tabs.fittingSize.width,height:36))
        tabs.layoutSubtreeIfNeeded()
        if let chosen { tabs.scrollToVisible(chosen.frame) }
    }
    @objc private func revealActiveTab(_ notification:Notification) {
        guard let mainPage, let index = mainPages.firstIndex(of:mainPage),
              tabs.arrangedSubviews.indices.contains(index*2) else { return }
        tabs.scrollToVisible(tabs.arrangedSubviews[index*2].frame)
    }
    func pageList() {
        let menu = NSMenu()
        for page in pages { menu.option(page.name + "   ·   " + page.session.profile.location(page.schema)) { [weak self] in self?.activate(page) }.state = current === page ? .on:.off }
        menu.popUp(positioning:nil,at:NSEvent.mouseLocation,in:nil)
    }
    func add(_ page:Page) { pages.append(page); activate(page) }
    func remove(_ page:Page) { closePages([page]) }
    func canClose(_ candidates:[Page]) -> Bool {
        let dirty = candidates.filter { $0.dirty }.count
        let running = candidates.filter { $0.job != nil }.count
        var warnings: [String] = []
        if dirty > 0 { warnings.append("\(dirty) 个标签页的未保存修改将丢失。") }
        if running > 0 { warnings.append("将请求停止 \(running) 个任务。已执行的数据库操作可能仍然有效。") }
        return warnings.isEmpty || ask("确认关闭？", warnings.joined(separator:"\n"), accept:"继续关闭", destructive:true)
    }
    func launch(_ s:Session,_ schema:String,sql:String = "",title:String? = nil,savedID:String? = nil) -> Page {
        serialNumber += 1
        let p = Page(self,s,schema,title ?? "查询 \(serialNumber)")
        p.savedID = savedID
        p.makeEditor(sql)
        add(p); p.editor?.focus()
        return p
    }
    func newQuery() {
        guard let (s,n) = context() else { return }
        _ = launch(s,n)
    }
    func tablePage(_ session:Session, _ relation:Relation,_ mode:Int = 0) {
        if let page = pages.first(where:{$0.session === session && $0.table == relation}) {
            activate(page); page.mode.selectedSegment = mode; page.loadTable(); return
        }
        let page = Page(self,session,relation.schema,relation.name)
        page.makeTable(relation)
        page.mode.selectedSegment = mode
        add(page); page.loadTable()
    }
    func context() -> (Session,String)? {
        if let page = current, floating[page] != nil { return (page.session,page.schema) }
        if let node = selected, let root = root(node.profile.id) {
            guard let s = sessions[node.profile.id], root.ready else { connect(root); return nil }
            return (s,node.schema ?? root.children.first?.title ?? "")
        }
        if let p = current { return (p.session,p.schema) }
        if let node = roots.first(where:{$0.ready}), let s = sessions[node.profile.id] { return (s,node.children.first?.title ?? "") }
        if let n = selected ?? roots.first { connect(n) } else { settings(nil) }
        return nil
    }
}
