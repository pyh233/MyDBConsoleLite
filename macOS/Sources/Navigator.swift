import AppKit

enum Category: String {
    case server = "连接", schema = "数据库", tables = "表", views = "视图", queries = "查询", object = "对象", saved = "已保存", history = "历史记录"
    var group:Bool { self == .tables || self == .views || self == .queries }
}

final class Node: NSObject {
    let profile:Profile
    let kind:Category
    let title:String
    let schema:String?
    var children = [Node]() { didSet { matches = nil } }
    // NSOutlineView asks for the count and then for each child individually.
    // Filter each group once per search, not once per row.
    private var matches: (key: String, nodes: [Node])?
    func matchingChildren(_ key: String) -> [Node] {
        guard kind.group, !key.isEmpty else { matches = nil; return children }
        if let matches, matches.key == key { return matches.nodes }
        let nodes = children.filter { $0.title.localizedCaseInsensitiveContains(key) }
        matches = (key, nodes)
        return nodes
    }
    var relations = [Relation]()
    var relation:Relation?
    var query:SavedSQL?
    var displayTitle: String { kind == .server ? profile.displayName : title }
    lazy var labelWidth: CGFloat = {
        let weight: NSFont.Weight = kind == .server || kind == .schema ? .semibold : .regular
        return ceil((displayTitle as NSString).size(withAttributes:[.font:NSFont.systemFont(ofSize:13,weight:weight)]).width)
    }()
    var afterFavoriteLoad: (() -> Void)?
    var afterLoad = [() -> Void]()
    var reconnecting = false
    // Main-thread generation. A job can start and finish while a new connection is opening.
    var operation = UUID()
    var reloadRequested = false
    var loading = false
    var ready = false
    init(_ p:Profile,_ kind:Category = .server,_ title:String? = nil,_ schema:String? = nil) {
        self.profile = p; self.kind = kind; self.title = title ?? p.name; self.schema = schema
    }
    var image:(String,NSColor) {
        switch kind {
        case .server: return ("externaldrive.connected.to.line.below.fill",loading ? Ink.amber:ready ? Ink.green:Ink.sub)
        case .schema: return ("cylinder.split.1x2.fill",Ink.amber)
        case .tables,.views,.queries: return ("folder.fill",kind == .tables ? Ink.blue : kind == .views ? Ink.teal:.systemIndigo)
        case .object: return relation?.view == true ? ("square.on.square",Ink.teal):("tablecells",Ink.blue)
        default:return ("doc.text",.systemIndigo)
        }
    }
}
final class Tree:NSOutlineView {
    weak var console:Console?
    private(set) var fittingSidebarWidth: CGFloat = 236
    private var measurementPending = false
    private var nameWidth:CGFloat = 176

    @objc func updateDocumentWidth(_ notification:Notification? = nil) {
        guard let column = outlineTableColumn, let scroll = enclosingScrollView else { return }
        let width = max(nameWidth, scroll.contentView.bounds.width)
        if abs(column.width - width) > 0.5 { column.width = width }
        if abs(frame.width - width) > 0.5 { setFrameSize(NSSize(width:width,height:frame.height)) }
    }
    func measureNames() {
        guard !measurementPending else { return }
        measurementPending = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.measurementPending = false
            var width: CGFloat = 176
            for i in 0..<self.numberOfRows {
                guard let node = self.item(atRow:i) as? Node else { continue }
                let accessory: CGFloat = node.kind.group ? 46 : (node.kind == .server && node.profile.readOnly ? 20 : 0)
                width = max(width, node.labelWidth + CGFloat(self.level(forRow:i)) * self.indentationPerLevel + 65 + accessory)
            }
            self.fittingSidebarWidth = max(218,width + 17)
            self.nameWidth = width
            self.updateDocumentWidth()
        }
    }
    override func reloadData() {
        super.reloadData()
        measureNames()
    }
    override func reloadItem(_ item: Any?, reloadChildren: Bool) {
        super.reloadItem(item,reloadChildren:reloadChildren)
        measureNames()
    }
    override func menu(for event:NSEvent) -> NSMenu? {
        let index = row(at:convert(event.locationInWindow,from:nil))
        if index >= 0 { selectRowIndexes(IndexSet(integer:index),byExtendingSelection:false) }
        return console?.treeMenu(index < 0 ? nil : item(atRow:index) as? Node)
    }
    override func keyDown(with event:NSEvent) {
        if event.keyCode == 36, selectedRow >= 0 { console?.openNode(item(atRow:selectedRow) as? Node) }
        else { super.keyDown(with:event) }
    }
}
extension Console:NSOutlineViewDataSource, NSOutlineViewDelegate, NSSearchFieldDelegate {
    func sidebar() -> NSView {
        tree.console = self; tree.headerView = nil; tree.dataSource = self; tree.delegate = self
        tree.style = .plain; tree.rowHeight = 26; tree.indentationPerLevel = 13
        tree.backgroundColor = Ink.nav; tree.focusRingType = .none; tree.intercellSpacing = .init(width:0,height:1)
        tree.selectionHighlightStyle = .regular
        let c = NSTableColumn(identifier:.init("connections")); c.resizingMask = []
        tree.addTableColumn(c); tree.outlineTableColumn = c
        tree.autoresizingMask = []
        tree.columnAutoresizingStyle = .noColumnAutoresizing
        c.minWidth = 100; c.width = 218
        tree.target = self; tree.doubleAction = #selector(openTree)
        let scroll = NSScrollView(); scroll.hasVerticalScroller = true; scroll.hasHorizontalScroller = true; scroll.autohidesScrollers = true; scroll.drawsBackground = false; scroll.documentView = tree
        scroll.contentView.postsFrameChangedNotifications = true
        NotificationCenter.default.addObserver(tree,selector:#selector(Tree.updateDocumentWidth(_:)),name:NSView.frameDidChangeNotification,object:scroll.contentView)
        search.placeholderString = "搜索连接和对象"; search.controlSize = .regular; search.delegate = self
        let plus = button("","plus",Ink.sub,tip:"新增连接"){[weak self] in self?.settings(nil)}
        let reload = button("","arrow.clockwise",Ink.sub,tip:"刷新连接树"){ [weak self] in
            guard let self, let n = self.selected ?? self.roots.first, let r = self.root(n.profile.id) else { return }
            self.refreshRoot(r)
        }
        let top = row([textLabel("连接",13,Ink.dark,.semibold),space(),reload,plus],1,11).height(36)
        return column([top,row([search.flex()],0,10).height(30),NSView().height(7),scroll.flex(.vertical)]).bg(Ink.nav)
    }
    func root(_ id:String) -> Node? { roots.first{$0.profile.id == id} }
    func schemaNode(_ id:String,_ name:String) -> Node? { root(id)?.children.first{$0.title == name} }
    var keyword:String { search.stringValue.trimmingCharacters(in:.whitespacesAndNewlines) }
    func children(_ parent:Node?) -> [Node] {
        let key = keyword
        if let parent { return parent.matchingChildren(key) }
        return key.isEmpty ? roots : roots.filter{$0.ready || $0.displayTitle.localizedCaseInsensitiveContains(key)}
    }
    func outlineView(_ outlineView:NSOutlineView,numberOfChildrenOfItem item:Any?) -> Int { children(item as? Node).count }
    func outlineView(_ outlineView:NSOutlineView,child index:Int,ofItem item:Any?) -> Any { children(item as? Node)[index] }
    func outlineView(_ outlineView:NSOutlineView,isItemExpandable item:Any) -> Bool {
        guard let n = item as? Node else { return false }
        return n.kind == .server || n.kind == .schema || !children(n).isEmpty
    }
    func outlineView(_ outlineView:NSOutlineView,viewFor tableColumn:NSTableColumn?,item:Any) -> NSView? {
        guard let n = item as? Node else { return nil }
        let title = textLabel(n.displayTitle,13,n.kind == .server ? n.profile.environmentColor ?? Ink.dark : Ink.dark,n.kind == .server || n.kind == .schema ? .semibold:.regular).flex()
        let img = n.image
        var items:[NSView] = [icon(img.0,img.1,13).width(18),title]
        if n.kind.group || n.loading { items.append(textLabel(n.loading ? "…" : String(children(n).count),11,Ink.sub)) }
        if n.kind == .server && n.profile.readOnly { items.append(icon("lock.fill",Ink.sub,11)) }
        let cell = NSTableCellView()
        cell.fill(row(items,5,4)); cell.toolTip = n.kind == .server ? n.profile.detail : n.title
        if let comment = n.relation?.comment, !comment.isEmpty { cell.toolTip = n.title + "\n" + comment }
        return cell
    }
    func outlineViewItemDidExpand(_ notification:Notification) { tree.measureNames() }
    func outlineViewItemDidCollapse(_ notification:Notification) { tree.measureNames() }
    func outlineViewSelectionDidChange(_ notification: Notification) {
        guard tree.selectedRow >= 0, let n = tree.item(atRow:tree.selectedRow) as? Node else {
            if selected?.relation != nil {
                selected = nil
                inspect(current?.session, current?.selectedRelation)
            }
            return
        }
        selected = n
        if let t = n.relation { inspect(sessions[n.profile.id], t) }
        else { inspect(current?.session, current?.selectedRelation) }
    }
    func outlineView(_ outlineView:NSOutlineView,shouldExpandItem item:Any) -> Bool {
        guard let node = item as? Node else { return false }
        if node.kind == .server && !node.ready {
            DispatchQueue.main.async { [weak self] in self?.connect(node) }
            return false
        }
        if node.kind == .schema && !node.ready {
            DispatchQueue.main.async { [weak self] in self?.load(node) }
            return false
        }
        return true
    }
    func controlTextDidChange(_ obj:Notification) {
        tree.reloadData()
        for r in roots where r.ready {
            for n in r.children where n.ready {
                if !keyword.isEmpty { tree.expandItem(n); for g in n.children { tree.expandItem(g) } }
            }
        }
    }
    @objc func openTree() { if tree.clickedRow >= 0 { openNode(tree.item(atRow:tree.clickedRow) as? Node) } }
    func openNode(_ node:Node?) {
        guard let n = node else { return }
        selected = n
        switch n.kind {
        case .server: if !n.ready { connect(n) } else { toggle(n) }
        case .schema: if !n.ready { load(n) } else { toggle(n) }
        case .object: if let s = sessions[n.profile.id], let t = n.relation { tablePage(s,t) }
        case .saved: if let q = n.query { openSaved(q) }
        default: browse(n.kind)
        }
    }
    func toggle(_ n:Node) { if tree.isItemExpanded(n) { tree.collapseItem(n) } else { tree.expandItem(n) } }
    func focusNode(_ node:Node) {
        if let r = root(node.profile.id) { tree.expandItem(r) }
        if !node.ready && node.kind == .schema { load(node) }
        let i = tree.row(forItem:node)
        if i >= 0 { tree.selectRowIndexes(IndexSet(integer:i),byExtendingSelection:false); tree.scrollRowToVisible(i) }
        selected = node
    }
    func settings(_ node:Node?) {
        if let node, sessions[node.profile.id] != nil {
            guard ask("断开连接后编辑？","将关闭「\(node.title)」的标签页并断开会话。未提交的事务可能回滚。",accept:"继续"), disconnect(node) else { return }
        }
        ConnectionDialog.present(node?.profile) { [weak self] p, password in
            guard let self else { return }
            let root = Node(p)
            if let i = self.profiles.firstIndex(where:{$0.id == p.id}) { self.profiles[i] = p; self.roots[i] = root }
            else { self.profiles.append(p); self.roots.append(root) }
            self.search.stringValue = ""; self.persist(); self.tree.reloadData()
            self.selected = root; self.connect(root,password:password)
        }
    }
    func connect(_ node:Node,password:String? = nil) {
        let p = node.profile
        guard let r = root(p.id), !r.loading, !r.ready else { return }
        var secret = password ?? ""
        if password == nil && p.kind != .sqlite {
            guard let value = (p.savePassword ? Store.password(p.id):nil) ?? prompt("连接到 \(p.name)",p.detail + "\n请输入密码，可留空。",secret:true) else { r.afterFavoriteLoad = nil; return }
            secret = value
        }
        let s = Session(p); sessions[p.id] = s
        selected = r
        r.loading = true; tree.reloadItem(r)
        status.stringValue = "正在连接 \(p.name)…"
        s.connect(secret) { [weak self] response in
            guard let self, self.sessions[p.id] === s else { return }
            r.loading = false
            switch response {
            case .failure(let error):
                r.afterFavoriteLoad = nil; self.sessions[p.id] = nil; s.close()
                self.tree.reloadItem(r); self.status.stringValue = "连接失败"
                warn(error.localizedDescription,"无法连接到 " + p.name)
            case .success(let names): self.connected(r,names)
            }
        }
    }
    func connected(_ r:Node,_ names:[String], focus:Bool = true) {
        let p = r.profile
        let focused = selected?.profile.id == p.id
        let previous = focused ? selected?.schema : nil
        r.ready = true
        r.children = names.map{ Node(p,.schema,$0,$0) }
        tree.reloadItem(r,reloadChildren:true); tree.expandItem(r)
        let first = r.children.first(where:{$0.schema == previous}) ?? r.children.first
        if focused {
            selected = first ?? r
            status.stringValue = "已连接到 \(p.name)    ·    \(names.count) 个库或模式"
        }
        if focus && focused && r.afterFavoriteLoad == nil {
            if let first { focusNode(first) }
            if current == nil && !demoOnOpen && first == nil { newQuery() }
        }
        for page in pages where page.session.profile.id == p.id && page.editor != nil {
            var options = names
            if !options.contains(page.schema) && !page.schema.isEmpty { options.append(page.schema) }
            page.picker.removeAllItems()
            page.picker.addItems(withTitles:options)
            if !page.schema.isEmpty { page.picker.selectItem(withTitle:page.schema) }
            else if let name = options.first { page.schema = name }
        }
        let resume = r.afterFavoriteLoad
        r.afterFavoriteLoad = nil
        resume?()
    }
    func refreshRoot(_ r:Node) {
        guard let s = sessions[r.profile.id], r.ready else { connect(r); return }
        s.submit({ try Catalog.namespaces($0,r.profile) }) { [weak self] response in
            guard let self, self.sessions[r.profile.id] === s else { return }
            do { self.connected(r,try response.get()) } catch { warn(error.localizedDescription) }
        }
    }
    @discardableResult func disconnect(_ r:Node) -> Bool {
        let closing = pages.filter{$0.session.profile.id == r.profile.id}
        guard closePages(closing) else { return false }
        r.afterFavoriteLoad = nil
        for child in r.children { child.afterFavoriteLoad = nil; child.afterLoad.removeAll() }
        let next = selected.flatMap { $0.profile.id != r.profile.id ? $0 : nil }
            ?? mainPage.flatMap { schemaNode($0.session.profile.id, $0.schema) ?? root($0.session.profile.id) }
        let disconnected = sessions.removeValue(forKey:r.profile.id)
        disconnected?.close()
        if let disconnected { forgetInspector(disconnected) }
        tree.collapseItem(r); r.ready = false; r.loading = false; r.children = []
        tree.reloadItem(r,reloadChildren:true)
        // New Query must not reopen a disconnected background server.
        selected = next ?? r
        return true
    }
    func load(_ n:Node,force:Bool = false,after:(()->Void)? = nil) {
        guard let s = sessions[n.profile.id], n.kind == .schema, schemaNode(n.profile.id,n.title) === n else { return }
        if n.loading {
            if let after { n.afterLoad.append(after) }
            if force { n.reloadRequested = true }
            return
        }
        if n.ready && !force { after?(); return }
        if let after { n.afterLoad.append(after) }
        n.loading = true; tree.reloadItem(n)
        s.submit({ try Catalog.relations($0,n.profile.kind,n.title) }) { [weak self] response in
            guard let self, self.sessions[n.profile.id] === s, self.schemaNode(n.profile.id,n.title) === n else { return }
            n.loading = false
            if n.reloadRequested {
                n.reloadRequested = false
                self.load(n,force:true)
                return
            }
            let callbacks = n.afterLoad
            n.afterLoad.removeAll()
            do {
                n.relations = try response.get(); n.ready = true
                self.rebuild(n)
                if self.demoOnOpen && s.profile.id == "demo" {
                    self.demoOnOpen = false
                    if let t = n.relations.first(where:{$0.name == "orders"}) { self.tablePage(s,t) }
                    if let q = self.saved.first(where:{$0.profile == "demo" && $0.sql == Store.sampleSQL}), n.relations.contains(where:{$0.name == "orders"}) {
                        self.openSaved(q); self.current?.run(true)
                    }
                    self.startup?()
                } else if self.selected === n && self.current?.session !== s && callbacks.isEmpty && n.afterFavoriteLoad == nil {
                    self.browse(.tables,in:s,schema:n.title)
                }
                for p in self.pages where p.category != nil && p.schema == n.title && p.session === s { self.browseAgain(p) }
                let resume = n.afterFavoriteLoad
                n.afterFavoriteLoad = nil
                callbacks.forEach { $0() }
                resume?()
            } catch { n.afterFavoriteLoad = nil; self.tree.reloadItem(n); warn(error.localizedDescription,"读取对象失败") }
        }
    }
    func rebuild(_ n:Node) {
        let p = n.profile
        let groups:[Category] = [.tables,.views,.queries]
        let expanded = n.children.filter{tree.isItemExpanded($0)}.map{$0.kind}
        let first = n.children.isEmpty
        n.children = groups.map { cat in
            let group = Node(p,cat,cat.rawValue,n.title)
            if cat == .queries {
                group.children = saved.filter{$0.profile == p.id && $0.schema == n.title}.map { q in
                    let leaf = Node(p,.saved,q.name,n.title); leaf.query = q; return leaf
                }
            } else {
                group.children = n.relations.filter{$0.view == (cat == .views)}.map { t in
                    let leaf = Node(p,.object,t.name,n.title); leaf.relation = t; return leaf
                }
            }
            return group
        }
        tree.reloadItem(n,reloadChildren:true); tree.expandItem(n)
        for g in n.children where expanded.contains(g.kind) || (first && g.kind != .views && g.children.count < 200) { tree.expandItem(g) }
    }
    func relationMenu(_ m:NSMenu,_ s:Session,_ t:Relation) {
        m.option("打开" + (t.view ? "视图":"表"),"tablecells"){[weak self] in self?.tablePage(s,t)}
        if !t.view {
            m.option("设计表格","square.and.pencil"){[weak self] in self?.designTable(s,t)}
        }
        m.option("查看信息","info.circle"){[weak self] in self?.inspect(s,t); self?.showInspector(true,ddl:false) }
        m.option("查看 DDL","chevron.left.forwardslash.chevron.right"){[weak self] in self?.inspect(s,t); self?.showInspector(true,ddl:true) }
        m.option("查看结构","list.bullet.rectangle"){[weak self] in self?.tablePage(s,t,1)}
        m.option("生成 SELECT","text.alignleft"){[weak self] in
            let k = s.profile.kind
            let sql = k == .sqlServer ? "SELECT TOP (100) * FROM \(t.ref(k));" : "SELECT * FROM \(t.ref(k)) LIMIT 100;"
            _ = self?.launch(s,t.schema,sql:sql)
        }
    }
    func treeMenu(_ n:Node?) -> NSMenu {
        let m = NSMenu()
        guard let n, let r = root(n.profile.id) else { m.option("新建连接…","plus"){[weak self] in self?.settings(nil)}; return m }
        if let s = sessions[n.profile.id], r.ready {
            if let t = n.relation {
                relationMenu(m,s,t)
                m.split()
            }
            schemaActions(m,s,n)
            if let q = n.query {
                m.option("打开查询"){[weak self] in self?.openSaved(q)}
                m.option("删除保存的查询…"){[weak self] in self?.deleteSaved(q)}
                m.split()
            }
            m.option("新建查询","square.and.pencil"){[weak self] in self?.selected = n; self?.newQuery()}
            m.option("新建表…","tablecells"){[weak self] in self?.selected = n; self?.design()}
            m.option("复制名称","doc.on.doc"){ clipboard(n.title) }
            m.option("刷新","arrow.clockwise"){[weak self] in self?.refreshRoot(r)}
            m.split()
            m.option("断开连接","power"){ [weak self] in
                if ask("断开「\(r.title)」？","关闭该连接的标签页，未提交的事务可能回滚。",accept:"断开") { _ = self?.disconnect(r) }
            }
        } else { m.option("打开连接"){[weak self] in self?.connect(r)} }
        if n.kind == .server {
            if r.ready {
                m.option("重新连接…","arrow.triangle.2.circlepath"){ [weak self] in self?.reconnect(r) }.isEnabled = !r.reconnecting
            }
            m.option("编辑连接…","slider.horizontal.3"){[weak self] in self?.settings(r)}
            m.option("移除连接…","trash"){ [weak self] in
                guard let self, ask("移除「\(r.title)」？","会移除本地连接及其保存的查询，数据库和文件不受影响。",accept:"移除",destructive:true), self.disconnect(r) else { return }
                if r.profile.savePassword { try? Store.setPassword(nil,id:r.profile.id) }
                self.saved.removeAll{$0.profile == r.profile.id}
                self.roots.removeAll{$0 === r}; self.profiles.removeAll{$0.id == r.profile.id}
                self.persist(); self.tree.reloadData(); self.selected = nil
            }
        }
        return m
    }
}
