import AppKit

// Build menus only on demand. A right-click must target the clicked tab
// even if another tab is selected or has an edited query.
final class TabContextMenu: NSMenu, NSMenuDelegate {
    private weak var app: Console?
    private weak var page: Page?

    init(_ app: Console, _ page: Page) {
        super.init(title: "")
        self.app = app
        self.page = page
        autoenablesItems = false
        delegate = self
    }
    required init(coder: NSCoder) { fatalError() }
    func menuNeedsUpdate(_ menu: NSMenu) {
        removeAllItems()
        if let page { app?.populateTabMenu(self, page) }
    }
}


// Keep the original Page, session, undo stack and result grid alive in either window.
extension Console {
    var mainPages: [Page] { pages.filter { floating[$0] == nil } }
    var current: Page? {
        if let active = NSApp.mainWindow, active !== window,
           let entry = floating.first(where: { $0.value === active }) { return entry.key }
        return mainPage
    }

    func populateTabMenu(_ menu: NSMenu, _ page: Page) {
        let detached = floating[page] != nil
        let group = detached ? [page] : mainPages
        let position = group.firstIndex(of: page)
        func command(_ title: String, enabled: Bool = true, _ action: @escaping (Console, Page) -> Void) {
            menu.option(title) { [weak self, weak page] in
                guard let self, let page, self.pages.contains(page) else { return }
                action(self, page)
            }.isEnabled = enabled
        }
        command("关闭") { $0.remove($1) }
        command("关闭其他选项卡", enabled: group.count > 1) { app, target in
            app.closePages(app.mainPages.filter { $0 !== target })
        }
        command("关闭右侧的选项卡", enabled: position.map { $0 + 1 < group.count } ?? false) { app, target in
            let visible = app.mainPages
            guard let index = visible.firstIndex(of: target) else { return }
            app.closePages(Array(visible.dropFirst(index + 1)))
        }
        command("全部关闭") { app, target in
            app.closePages(app.floating[target] == nil ? app.mainPages : [target])
        }
        menu.split()
        command(detached ? "移回主窗口" : "将选项卡移动到新窗口") { app, target in
            if app.floating[target] == nil { app.detachTab(target) }
            else { app.restoreTab(target) }
        }
        menu.split()
        command(isFavorite(page) ? "取消收藏" : "添加到收藏夹", enabled: canFavorite(page)) {
            $0.toggleFavorite($1)
        }
        command("在导航窗格中显示") { $0.locateTab($1) }
    }

    @discardableResult
    func closePages(_ candidates: [Page]) -> Bool {
        let closing = Set(candidates).intersection(pages)
        if closing.isEmpty { return true }
        guard canClose(Array(closing)) else { return false }
        let focus = mainPage
        let next = neighbor(excluding: closing)
        for page in closing {
            page.stop()
            dismissFloatingWindow(page)
        }
        pages.removeAll { closing.contains($0) }
        if let focus, closing.contains(focus) { activate(next) }
        else { renderTabs() }
        return true
    }

    private func neighbor(excluding removed: Set<Page>) -> Page? {
        let visible = mainPages
        let position = mainPage.flatMap { visible.firstIndex(of: $0) } ?? 0
        return visible.dropFirst(position).first { !removed.contains($0) }
            ?? visible.prefix(position).last { !removed.contains($0) }
    }

    func detachTab(_ page: Page) {
        guard mainPages.contains(page) else { return }
        let next = neighbor(excluding: [page])
        let size = NSSize(width: max(810, body.bounds.width), height: max(540, body.bounds.height + 36))
        let child = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                             styleMask: [.titled, .closable, .miniaturizable, .resizable],
                             backing: .buffered, defer: false)
        child.appearance = window.appearance
        child.isReleasedWhenClosed = false
        child.tabbingMode = .disallowed
        child.minSize = NSSize(width: 760, height: 460)
        child.delegate = self
        floating[page] = child
        if page === mainPage { activate(next) } else { renderTabs() }

        let back = button("移回主窗口", "arrow.down.left.square", Ink.blue) { [weak self, weak page] in
            if let page { self?.restoreTab(page) }
        }
        let location = textLabel(page.session.profile.location(page.schema), 12, Ink.sub).flex()
        let save = button("保存", "square.and.arrow.down", Ink.blue) { [weak self] in self?.saveQuery() }
        save.isHidden = page.editor == nil && page.designer == nil
        let header = row([back, separator(), location, space(), save], 8, 10).height(36).bg(Ink.gray)
        let content = NSView()
        page.restoreTable()
        content.fill(page.view)
        page.grid.restoreViewport()
        child.contentView = column([header, line(), content.flex(.vertical)])
        updateFloatingTitle(page, child)
        child.center()
        child.setFrameTopLeftPoint(NSPoint(x:window.frame.minX + 48, y:window.frame.maxY - 48))
        child.setFrame(child.constrainFrameRect(child.frame, to: window.screen), display: false)
        child.makeKeyAndOrderFront(nil)
        page.editor?.focus()
    }

    func updateFloatingTitle(_ page: Page, _ child: NSWindow) {
        child.title = page.name + " — " + page.session.profile.location(page.schema)
        child.isDocumentEdited = page.dirty
        if let header = (child.contentView as? NSStackView)?.arrangedSubviews.first as? NSStackView {
            let menu = header.menu ?? TabContextMenu(self, page)
            header.menu = menu
            header.arrangedSubviews.forEach { $0.menu = menu }
            header.arrangedSubviews.compactMap { $0 as? NSTextField }.first?.stringValue =
                page.session.profile.location(page.schema)
        }
    }

    private func dismissFloatingWindow(_ page: Page) {
        guard let child = floating.removeValue(forKey: page) else { return }
        page.view.removeFromSuperview()
        child.delegate = nil
        child.close()
    }

    func restoreTab(_ page: Page) {
        guard floating[page] != nil else { return }
        dismissFloatingWindow(page)
        window.makeKeyAndOrderFront(nil)
        activate(page)
        page.editor?.focus()
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if sender === window { NSApp.terminate(nil) }
        else if let page = floating.first(where: { $0.value === sender })?.key { restoreTab(page) }
        return false
    }
}
