import AppKit

// Saved only on explicit request. No login secret, result, file path for an
// external SQL editor, or write-back link to an existing saved query.
struct WorkspaceTab: Codable {
    let kind: DBKind
    let connection, host, user, database, schema, title: String
    let port: Int
    let table: String?
    let view: Bool
    let sql: String?

    init?(_ page: Page) {
        guard page.editor != nil || page.table != nil else { return nil }
        let p = page.session.profile
        kind = p.kind
        connection = p.id
        host = p.host
        user = p.user
        port = p.port
        database = p.database
        schema = page.schema
        title = page.name
        table = page.table?.name
        view = page.table?.view ?? false
        sql = page.editor?.text
    }

    func matches(_ p: Profile) -> Bool {
        connection == p.id && kind == p.kind && host == p.host && user == p.user &&
            port == p.port && database == p.database
    }
}

extension Console {
    private static let workspaceFile = "workspace.json"

    func saveWorkspace() {
        var snapshot: [WorkspaceTab] = []
        var bytes = 0
        for page in pages {
            guard let tab = WorkspaceTab(page) else { continue }
            bytes += tab.sql?.utf8.count ?? 0
            guard snapshot.count < 100, bytes <= 4 * 1024 * 1024 else {
                warn("工作区最多保存 100 个标签，SQL 文本合计最多 4 MB。请先单独保存大文件。")
                return
            }
            snapshot.append(tab)
        }
        guard !snapshot.isEmpty else { warn("请先打开表、视图或查询。"); return }
        guard ask("保存 \(snapshot.count) 个标签到本机？",
                  "将覆盖上次快照。SQL 草稿按明文保存，可能含敏感内容。快照包含连接目标（地址、用户名或数据库文件路径）、表和视图名称、查询文本。不会保存连接密码、结果、事务或表设计草稿。",
                  accept: "保存快照") else { return }
        if Store.save(snapshot, Self.workspaceFile) { status.stringValue = "已保存工作区快照" }
    }

    func clearWorkspace() {
        guard ask("清除本机工作区快照？", "不会关闭当前标签或删除已保存的查询。", accept:"清除", destructive:true) else { return }
        if Store.save([WorkspaceTab](), Self.workspaceFile) { status.stringValue = "已清除工作区快照" }
    }

    func restoreWorkspace() {
        let snapshot: [WorkspaceTab] = Store.read(Self.workspaceFile, [])
        guard !snapshot.isEmpty else { warn("没有已保存的工作区快照。"); return }
        guard ask("恢复上次保存的工作区？",
                  "仅恢复已连接且目标匹配的标签。查询作为独立草稿打开，表数据需手动刷新。不会自动连接或执行 SQL。",
                  accept: "恢复") else { return }
        let count = restoreTabs(snapshot)
        let summary = "已恢复 \(count) 个标签，跳过 \(snapshot.count - count) 个未连接、已变更或重复的标签。"
        status.stringValue = summary
        if count == 0 { warn(summary, "未恢复标签") }
    }

    @discardableResult func restoreTabs(_ tabs: [WorkspaceTab]) -> Int {
        var restored = 0
        for tab in tabs {
            guard let s = sessions[tab.connection], tab.matches(s.profile),
                  let root = root(tab.connection), root.ready else { continue }
            let node = schemaNode(tab.connection, tab.schema)
            guard node != nil || (tab.sql != nil && tab.schema.isEmpty && root.children.isEmpty) else { continue }
            let matching = pages.filter { $0.session === s && $0.schema == tab.schema }
            if let sql = tab.sql {
                guard !matching.contains(where: { $0.editor?.text == sql }) else { continue }
                let page = launch(s,tab.schema,sql:sql,title:tab.title)
                page.dirty = true
                page.setNote("恢复的独立草稿，未执行。请确认当前连接和数据库。")
            } else if let name = tab.table, let node {
                let target = Relation(schema: tab.schema, name: name, view: tab.view)
                guard !matching.contains(where: { $0.table == target }),
                      !node.ready || node.relations.contains(target) else { continue }
                let page = Page(self,s,tab.schema,name)
                page.makeTable(target)
                page.resetTable("已恢复标签，按 ⌘R 手动加载数据。")
                add(page)
            } else { continue }
            restored += 1
        }
        renderTabs()
        return restored
    }

    // Keep the old session until the replacement has finished logging in.
    // Never silently retry a write or assume that a transaction survived.
    func reconnect(_ node: Node) {
        let p = node.profile
        guard root(p.id) === node, node.ready, !node.reconnecting, let old = sessions[p.id] else { return }
        guard ask("重新连接「\(p.displayName)」？",
                  "未提交的事务可能回滚。保留查询草稿和表标签，关闭列表与设计页、清空旧结果。连接成功后请手动刷新或执行。",
                  accept: "重新连接") else { return }
        var password = ""
        if p.kind != .sqlite {
            guard let value = (p.savePassword ? Store.password(p.id) : nil) ??
                prompt("重新连接",p.detail + "\n请输入密码，可留空。", secret:true) else { return }
            password = value
        }
        reconnect(node, old: old, password: password)
    }

    func reconnect(_ node: Node, old: Session, password: String) {
        let p = node.profile
        guard !node.reconnecting, sessions[p.id] === old, node.ready, root(p.id) === node else { return }
        guard !pages.contains(where: { $0.session === old && ($0.job != nil || ($0.designer != nil && $0.dirty)) }) else {
            warn("请先结束正在运行的任务，处理未保存的表设计。")
            return
        }
        let operation = node.operation
        node.reconnecting = true
        let candidate = Session(p)
        status.stringValue = "正在重新连接 " + p.displayName
        candidate.connect(password) { [weak self, weak node] response in
            node?.reconnecting = false
            guard let self, let node, self.root(p.id) === node, self.sessions[p.id] === old else { candidate.close(); return }
            do {
                let names = try response.get()
                let affected = self.pages.filter { $0.session === old }
                let keep = affected.filter { $0.editor != nil || $0.table != nil }
                guard node.operation == operation, !affected.contains(where: { $0.job != nil || ($0.designer != nil && $0.dirty) }),
                      keep.allSatisfy({ names.contains($0.schema) || ($0.schema.isEmpty && names.isEmpty) }) else {
                    throw DBError("重连期间有新任务、未保存的表设计或无法访问的库。已保留原会话。")
                }
                let close = affected.filter { $0.table == nil && $0.editor == nil }
                guard self.closePages(close) else { candidate.close(); return }
                self.sessions[p.id] = candidate
                node.afterFavoriteLoad = nil
                keep.forEach { $0.rebind(candidate) }
                old.close()
                self.forgetInspector(old)
                self.connected(node, names, focus:false)
                if let page = self.mainPage, page.session === candidate { self.activate(page) }
                self.status.stringValue = "已重新连接 \(p.displayName)，请确认事务状态并手动刷新或执行。"
            } catch {
                candidate.close()
                self.status.stringValue = "重新连接失败"
                warn(error.localizedDescription, "未切换会话")
            }
        }
    }
}
