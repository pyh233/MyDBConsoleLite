import AppKit
import UniformTypeIdentifiers

extension Console {
    func openSaved(_ q:SavedSQL) {
        if let page = pages.first(where:{$0.savedID == q.id}) { activate(page); return }
        guard let s = sessions[q.profile] else { return }
        _ = launch(s,q.schema,sql:q.sql,title:q.name,savedID:q.id)
    }
    func deleteSaved(_ q:SavedSQL) {
        guard ask("移除已保存的查询？",q.name,accept:"移除",destructive:true) else { return }
        for p in pages where p.savedID == q.id { p.savedID = nil; p.dirty = true }
        saved.removeAll{$0.id == q.id}; persist(); renderTabs()
        if let n = schemaNode(q.profile,q.schema) { rebuild(n) }
        for p in pages where p.category == .queries { browseAgain(p) }
    }
    func openSQL() {
        guard let (s,n) = context() else { return }
        let panel = NSOpenPanel(); panel.title = "打开 SQL 文件"
        panel.allowedContentTypes = [UTType(filenameExtension:"sql") ?? .plainText,.plainText]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            guard (try url.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? 0) <= 8_388_608 else { throw DBError("编辑器最多打开 8 MB 的 SQL 文件。") }
            let sql = try String(contentsOf:url,encoding:.utf8)
            let page = launch(s,n,sql:sql,title:url.lastPathComponent)
            page.file = url
        } catch { warn(error.localizedDescription) }
    }
    func saveQuery(asFile:Bool = false) {
        if let designer = current?.designer, !asFile { designer.openPreview(); return }
        guard let page = current, let ed = page.editor else { warn("请先打开一个 SQL 查询。"); return }
        if asFile || page.file != nil {
            var target = page.file
            if asFile || target == nil {
                let panel = NSSavePanel()
                panel.nameFieldStringValue = page.name.hasSuffix(".sql") ? page.name:page.name + ".sql"
                guard panel.runModal() == .OK, let url = panel.url else { return }
                target = url
            }
            guard let target else { return }
            do {
                try ed.text.write(to:target,atomically:true,encoding:.utf8)
                page.dirty = false; page.name = target.lastPathComponent; page.file = target; page.savedID = nil
                renderTabs(); page.setNote("已保存到 " + target.path)
            } catch { warn(error.localizedDescription) }
            return
        }
        let pid = page.session.profile.id
        var q = SavedSQL(profile:pid,schema:page.schema,name:page.name,sql:ed.text)
        let old = saved.first(where:{$0.id == page.savedID})
        if let old { q.id = old.id }
        else {
            guard let name = prompt("保存查询","保存在本机「\(page.session.profile.name) / \(page.schema)」的查询列表中。",page.name)?.trimmingCharacters(in:.whitespacesAndNewlines), !name.isEmpty else { return }
            q.name = name
        }
        var updated = saved
        if let i = updated.firstIndex(where:{$0.id == q.id}) { updated[i] = q } else { updated.append(q) }
        guard Store.save(updated,"queries.json") else { return }
        saved = updated
        page.name = q.name; page.savedID = q.id; page.dirty = false
        renderTabs()
        if let node = schemaNode(pid,q.schema) { rebuild(node); if let g = node.children.last { tree.expandItem(g) } }
        if let old, old.schema != q.schema, let n = schemaNode(pid,old.schema) { rebuild(n) }
        for p in pages where p.category == .queries { browseAgain(p) }
        page.setNote("已保存查询「\(q.name)」")
    }
    // Snippets share the local queries collection. Editing/deleting an entry
    // uses the same paths as a saved query, with no second in-memory index.
    func saveSelection() {
        guard let page = current, let editor = page.editor else { warn("请先打开查询编辑器。"); return }
        let text = editor.selectedText
        guard !text.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty, text.utf8.count <= 65536 else {
            warn("请选中不超过 64 KB 的 SQL 片段。"); return
        }
        let profile = page.session.profile
        guard let name = prompt("保存 SQL 片段","以明文保存在本机「\(profile.location(page.schema))」的查询列表中。")?
                .trimmingCharacters(in:.whitespacesAndNewlines), !name.isEmpty else { return }
        let item = SavedSQL(profile:profile.id,schema:page.schema,name:name,sql:text)
        let updated = saved + [item]
        guard Store.save(updated,"queries.json") else { return }
        saved = updated
        if let node = schemaNode(profile.id,page.schema) { rebuild(node) }
        for p in pages where p.category == .queries { browseAgain(p) }
        page.setNote("已保存片段「\(name)」")
    }

    func insertSnippet() {
        guard let page = current, page.editor != nil else { warn("请先打开一个 SQL 查询。"); return }
        let menu = NSMenu()
        let p = page.session.profile
        for item in saved where item.profile == p.id && item.schema == page.schema && item.sql.utf8.count <= 65536 {
            menu.option(item.name, "doc.text") { [weak page] in page?.editor?.insert(item.sql) }
        }
        if menu.items.isEmpty { menu.addItem(withTitle:"可将选区存为此库的常用片段",action:nil,keyEquivalent:"") }
        menu.split()
        if let relation = selected?.relation, selected?.profile.id == p.id, relation.schema == page.schema {
            let target = relation.ref(p.kind)
            let sample = p.kind == .sqlServer ? "SELECT TOP (100) * FROM " + target + ";" : "SELECT * FROM " + target + " LIMIT 100;"
            menu.option("查看 " + relation.name + " 前 100 行") { [weak page] in page?.editor?.insert(sample) }
        }
        menu.option("查询当前时间") { [weak page] in page?.editor?.insert("SELECT CURRENT_TIMESTAMP;") }
        menu.popUp(positioning:nil,at:NSEvent.mouseLocation,in:nil)
    }

    func design() {
        guard let (s,n) = context() else { return }
        if s.profile.readOnly { warn("当前连接是只读模式。"); return }
        guard !n.isEmpty else { warn("请先选择数据库。"); return }
        TableDesigner.present(s, schema: n) { [weak self] sql in
            guard let self, self.sessions[s.profile.id] === s else { return }
            let p = self.launch(s,n,sql:sql,title:"新建表")
            p.setNote("检查建表语句后，按 ⌘ Return 执行。")
        }
    }
    func showHistory() { browse(.history) }
    func browse(_ category:Category) {
        guard let (s,n) = context() else { return }
        browse(category,in:s,schema:n)
    }
    func browse(_ category:Category,in s:Session,schema n:String) {
        guard sessions[s.profile.id] === s else { return }
        guard let node = schemaNode(s.profile.id,n) else { warn("请先选择一个数据库或模式。"); return }
        if !node.ready {
            let selection = selected
            let origin = current
            load(node) { [weak self, weak node, weak selection, weak origin] in
                guard let self, let node, self.schemaNode(s.profile.id,n) === node,
                      self.selected === selection, self.current === origin else { return }
                self.browse(category,in:s,schema:n)
            }
            return
        }
        if let group = node.children.first(where:{$0.kind == category}) {
            tree.expandItem(node); tree.expandItem(group); focusNode(group)
        }
        if let page = pages.first(where:{$0.category == category && $0.session === s && $0.schema == n}) {
            activate(page); browseAgain(page); return
        }
        let p = Page(self,s,n,category.rawValue + " · " + n)
        p.category = category
        let action = button(category == .tables ? "新建表":"新建查询","plus.circle.fill",Ink.green) { [weak self] in
            if category == .tables { self?.design() } else { self?.newQuery() }
        }
        let title = textLabel(n + "   /   " + category.rawValue,13,Ink.dark,.medium).flex()
        title.toolTip = s.profile.name + " / " + n
        var tools: [NSView] = [icon("folder.fill"),title]
        if category == .tables {
            let design = button("设计表格","tablecells.badge.ellipsis", Ink.blue) { [weak self, weak p] in
                guard let t = p?.selectedRelation else { return }
                self?.designTable(s,t)
            }
            design.isEnabled = false
            p.designButton = design
            tools.append(design)
        } else { tools.append(textLabel("双击打开",12,Ink.sub)) }
        let head = row(tools + [separator(),action],9,13).height(42).bg(.white)
        p.view.fill(column([head,line(),p.grid.flex(.vertical)]))
        add(p); browseAgain(p)
    }
    func browseAgain(_ page:Page) {
        let s = page.session, n = page.schema
        guard let node = schemaNode(s.profile.id,n), let cat = page.category else { return }
        page.grid.sqlColumn = cat == .history ? 2 : cat == .queries ? 1 : nil
        switch cat {
        case .history:
            let entries = history.filter{$0.1 == s.profile.id}
            page.result = QueryResult(columns:["执行时间","库 / 模式","SQL"],rows:entries.map{[$0.0,$0.2,$0.3]})
            page.grid.onEdit = { [weak self] i,_ in _ = self?.launch(s,entries[i].2,sql:entries[i].3) }
        case .queries:
            let entries = saved.filter{$0.profile == s.profile.id && $0.schema == n}
            page.result = QueryResult(columns:["查询名称","SQL"],rows:entries.map{[$0.name,$0.sql]})
            page.grid.onEdit = { [weak self] i,_ in self?.openSaved(entries[i]) }
        default:
            displayRelations(page, node.relations.filter{$0.view == (cat == .views)})
            return
        }
        page.grid.display(page.result)
        page.setNote("共 \(page.result.rows.count) 项" + (cat == .history ? "  ·  只保留本次运行的最近 100 条记录，退出后清空":""))
    }
}

extension Relation {
    static let mysqlHeadings = ["名称","行","数据长度","引擎","创建日期","修改日期","字符集","排序规则","注释"]

    var listedCount:String {
        estimatedRows?.formatted(.number.locale(Locale(identifier:"en_US"))) ?? ""
    }
    var listedSize:String {
        guard let dataLength else { return "" }
        return Relation.byteSize(dataLength)
    }
    func listText(_ title:String) -> String {
        switch title {
        case "名称": return name
        case "行": return listedCount
        case "数据长度": return listedSize
        case "引擎","访问方法": return engine ?? ""
        case "创建日期": return createdAt ?? ""
        case "修改日期": return updatedAt ?? ""
        case "字符集": return charset ?? ""
        case "排序规则": return collation ?? ""
        case "注释": return comment
        default: return ""
        }
    }
    func precedes(_ other:Relation, by column:String) -> Bool {
        switch column {
        case "行": return (estimatedRows ?? -1) < (other.estimatedRows ?? -1)
        case "数据长度": return (dataLength ?? -1) < (other.dataLength ?? -1)
        default: return listText(column).localizedStandardCompare(other.listText(column)) == .orderedAscending
        }
    }
}

extension Console {
    private func displayRelations(_ page: Page, _ objects: [Relation]) {
        let profile = page.session.profile
        let tables = page.category == .tables
        let detailed = tables && profile.kind == .mysql
        let selected = page.selectedRelation
        let grid = page.grid
        grid.onSelectionChange = nil
        grid.objectList = detailed
        var list = objects
        if let key = page.sortColumn {
            list.sort { page.ascending ? $0.precedes($1,by:key) : $1.precedes($0,by:key) }
        }
        let headings: [String]
        if detailed { headings = Relation.mysqlHeadings }
        else if tables && profile.kind == .sqlServer { headings = ["名称","创建日期","修改日期","注释"] }
        else if tables && profile.kind == .postgres { headings = ["名称","行","访问方法","注释"] }
        else { headings = ["名称","注释"] }
        page.listedRelations = list
        page.result = QueryResult(columns:headings,rows:list.map { t in headings.map { t.listText($0) } })
        let tips = headings.map { $0 == "行" ? "数据库统计的估算行数" : "" }
        grid.display(page.result,comments:tips,sortColumn:page.sortColumn,ascending:page.ascending,rowToolTips:list.map(\.comment))
        if let selected, let index = list.firstIndex(of:selected) { grid.selectRow(index) }
        grid.onEdit = { [weak self, weak page] i,_ in
            if let page { self?.tablePage(page.session,page.listedRelations[i]) }
        }
        grid.onMenu = { [weak self, weak page] menu, index in
            guard let self, let page else { return }
            self.relationMenu(menu, page.session, page.listedRelations[index])
            menu.split()
        }
        grid.onSort = { [weak self, weak page] key in
            guard let page else { return }
            page.ascending = page.sortColumn == key ? !page.ascending : true
            page.sortColumn = key
            self?.browseAgain(page)
        }
        grid.onSelectionChange = { [weak self, weak page] in
            guard let self, let page, self.current === page else { return }
            page.designButton?.isEnabled = page.grid.selectedRows.count == 1
            self.inspect(page.session,page.selectedRelation)
        }
        grid.onSelectionChange?()
        page.setNote("共 \(list.count) 项  ·  双击打开" + (headings.contains("行") ? "  ·  行数为估算值" : ""))
    }
}
