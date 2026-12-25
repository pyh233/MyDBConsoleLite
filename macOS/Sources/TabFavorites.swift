import AppKit

// Store object identities only. Query text stays in queries.json and a modified
// designer or editor is never serialized when a tab is bookmarked.
private struct TabFavorite: Codable, Equatable {
    enum Kind: String, Codable {
        case table, view, design, query, tables, views, queries, history
    }

    let profile: String
    let schema: String
    let kind: Kind
    let target: String

    init?(_ page: Page) {
        profile = page.session.profile.id
        if let id = page.savedID {
            kind = .query
            target = id
            schema = "" // The saved query can later move to a different schema.
            return
        }
        schema = page.schema
        if let table = page.designer?.table {
            kind = .design
            target = table.name
        } else if let table = page.table {
            kind = table.view ? .view : .table
            target = table.name
        } else {
            target = ""
            switch page.category {
            case .tables: kind = .tables
            case .views: kind = .views
            case .queries: kind = .queries
            case .history: kind = .history
            default: return nil
            }
        }
    }

    var group: Category {
        switch kind {
        case .table, .design, .tables: return .tables
        case .view, .views: return .views
        case .query, .queries: return .queries
        case .history: return .history
        }
    }

    var symbolName: String {
        switch kind {
        case .table: return "tablecells"
        case .view: return "square.on.square"
        case .design: return "square.and.pencil"
        case .query: return "doc.text"
        case .history: return "clock.arrow.circlepath"
        default: return "folder"
        }
    }

    static var items: [TabFavorite] = Store.read("favorites.json", [])
}

extension Console: NSMenuDelegate {
    func canFavorite(_ page: Page) -> Bool { TabFavorite(page) != nil }

    func isFavorite(_ page: Page) -> Bool {
        guard let item = TabFavorite(page) else { return false }
        return TabFavorite.items.contains(item)
    }

    func toggleFavorite(_ page: Page) {
        guard let item = TabFavorite(page) else {
            warn("请先将查询保存到当前连接的「查询」列表，再添加到收藏夹。")
            return
        }
        changeFavorite(item)
    }

    private func changeFavorite(_ item: TabFavorite) {
        var updated = TabFavorite.items
        let remove = updated.contains(item)
        if remove { updated.removeAll { $0 == item } }
        else { updated.insert(item, at: 0) }
        guard Store.save(updated, "favorites.json") else { return }
        TabFavorite.items = updated
        status.stringValue = remove ? "已取消收藏" : "已添加到收藏夹"
        renderTabs()
    }

    func installFavoritesMenu(_ menu: NSMenu) {
        menu.autoenablesItems = false
        menu.delegate = self
        menuNeedsUpdate(menu)
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let marked = current.map(isFavorite) ?? false
        let toggle = menu.option(marked ? "取消收藏" : "收藏当前标签页", marked ? "star.fill" : "star", key: "d") { [weak self] in
            if let page = self?.current { self?.toggleFavorite(page) }
        }
        toggle.isEnabled = current.map(canFavorite) ?? false
        if current?.editor != nil && !toggle.isEnabled {
            toggle.title = "保存查询后可收藏"
        }
        menu.option("在导航中定位", "scope", key: "l", mods: [.command, .option]) { [weak self] in
            if let page = self?.current { self?.locateTab(page) }
        }.isEnabled = current != nil
        menu.split()
        guard !TabFavorite.items.isEmpty else {
            menu.option("暂无收藏") {}.isEnabled = false
            return
        }
        let remove = NSMenu(title: "移除收藏")
        for item in TabFavorite.items {
            let connection = root(item.profile)?.profile.displayName
            let query = item.kind == .query ? saved.first { $0.id == item.target && $0.profile == item.profile } : nil
            let name: String
            switch item.kind {
            case .query: name = query?.name ?? "查询已删除"
            case .design: name = "设计 · " + item.target
            case .table, .view: name = item.target
            default: name = item.group.rawValue
            }
            let path = [connection ?? "连接已删除", query?.schema ?? item.schema, name]
                .filter { !$0.isEmpty }.joined(separator: "  /  ")
            let entry = menu.option(path, item.symbolName) { [weak self] in self?.openFavorite(item) }
            entry.isEnabled = connection != nil && (item.kind != .query || query != nil)
            remove.option(path, item.symbolName) { [weak self] in self?.changeFavorite(item) }
        }
        menu.split()
        let removal = NSMenuItem(title: remove.title, action: nil, keyEquivalent: "")
        removal.submenu = remove
        menu.addItem(removal)
    }

    private func openFavorite(_ item: TabFavorite) {
        guard TabFavorite.items.contains(item) else { return }
        if let page = pages.first(where: { TabFavorite($0) == item }) {
            activate(page)
            return
        }
        guard let server = root(item.profile) else { return }
        if !server.ready {
            if !server.loading { connect(server) }
            if server.loading {
                server.afterFavoriteLoad = { [weak self] in self?.openFavorite(item) }
            }
            return
        }
        guard let session = sessions[item.profile] else { return }
        if item.kind == .query {
            if let query = saved.first(where: { $0.id == item.target && $0.profile == item.profile }) {
                openSaved(query)
            }
            return
        }
        guard let schema = schemaNode(item.profile, item.schema) else {
            warn("当前连接中找不到「\(item.schema)」，请检查数据库名称和访问权限。")
            return
        }
        if !schema.ready || schema.loading {
            schema.afterFavoriteLoad = { [weak self] in self?.openFavorite(item) }
            if !schema.loading { load(schema) }
            return
        }
        switch item.kind {
        case .table, .view, .design:
            guard let relation = schema.relations.first(where: { $0.name == item.target && $0.view == (item.kind == .view) }) else {
                warn("在「\(item.schema)」中找不到「\(item.target)」，请刷新连接树后重试。")
                return
            }
            if item.kind == .design { designTable(session, relation) }
            else { tablePage(session, relation) }
        default:
            selected = schema
            browse(item.group)
        }
    }

    func locateTab(_ page: Page) {
        guard pages.contains(page), let server = root(page.session.profile.id), server.ready else { return }
        window.makeKeyAndOrderFront(nil)
        let item = TabFavorite(page)
        let query = saved.first { $0.id == page.savedID && $0.profile == server.profile.id }
        let name = query?.schema ?? page.schema
        guard let schema = schemaNode(server.profile.id, name) else {
            focusNode(server)
            return
        }
        if !schema.ready || schema.loading {
            schema.afterFavoriteLoad = { [weak self, weak page] in
                if let page { self?.locateTab(page) }
            }
            if !schema.loading { load(schema) }
            return
        }
        let group = schema.children.first { $0.kind == (item?.group ?? .queries) }
        let leaf = group?.children.first { child in
            if let query { return child.query?.id == query.id }
            if let table = page.table ?? page.designer?.table { return child.relation?.name == table.name }
            return false
        }
        if let leaf, !keyword.isEmpty, !leaf.title.localizedCaseInsensitiveContains(keyword) {
            search.stringValue = ""
            tree.reloadData()
        }
        tree.expandItem(server)
        tree.expandItem(schema)
        if let group, leaf != nil { tree.expandItem(group) }
        focusNode(leaf ?? group ?? schema)
        window.makeFirstResponder(tree)
    }
}
