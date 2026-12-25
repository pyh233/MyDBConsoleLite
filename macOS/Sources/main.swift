import AppKit

final class AppDelegate:NSObject,NSApplicationDelegate {
    var console:Console!
    func applicationDidFinishLaunching(_ notification:Notification) {
        console = Console()
        menus(console)
        console.show()
        #if TESTING
        smokeStart(console)
        #endif
    }
    func applicationShouldTerminate(_ sender:NSApplication) -> NSApplication.TerminateReply {
        guard let console else { return .terminateNow }
        guard console.canClose(console.pages) else { return .terminateCancel }
        console.sessions.values.forEach{$0.close()}
        return .terminateNow
    }
    func menus(_ c:Console) {
        let bar = NSMenu()
        func submenu(_ title:String) -> NSMenu {
            let m = NSMenu(title:title); let item = NSMenuItem()
            item.submenu = m; bar.addItem(item); return m
        }
        let app = submenu("MyDBConsole Lite")
        app.option("关于 MyDBConsole Lite"){ NSApp.orderFrontStandardAboutPanel(nil) }
        app.option("检查更新…"){ Task { @MainActor in Updates.check() } }
        app.split(); app.option("隐藏 MyDBConsole Lite",key:"h"){ NSApp.hide(nil) }
        app.option("退出 MyDBConsole Lite",key:"q"){ NSApp.terminate(nil) }
        let file = submenu("文件")
        file.option("新建连接…",key:"n"){ c.settings(nil) }
        file.option("新建查询",key:"t"){ c.newQuery() }
        file.option("新建表…",key:"n",mods:[.command,.shift]){ c.design() }
        file.split(); file.option("打开 SQL…",key:"o"){ c.openSQL() }
        file.option("保存查询",key:"s"){ c.saveQuery() }
        file.option("另存为 SQL 文件…",key:"s",mods:[.command,.shift]){ c.saveQuery(asFile:true) }
        file.split(); file.option("导入…"){ c.importFile() }; file.option("导出…"){ c.export() }
        file.split()
        file.option("保存当前工作区…"){ c.saveWorkspace() }
        file.option("恢复工作区…"){ c.restoreWorkspace() }
        file.option("清除工作区快照…"){ c.clearWorkspace() }
        file.split(); file.option("关闭标签页",key:"w"){ if let p = c.current { c.remove(p) } else { c.window.performClose(nil) } }
        let edit = submenu("编辑")
        func native(_ name:String,_ sel:String,_ key:String,_ shift:Bool = false) {
            let item = edit.addItem(withTitle:name,action:NSSelectorFromString(sel),keyEquivalent:key)
            item.keyEquivalentModifierMask = shift ? [.command,.shift]:[.command]
        }
        native("撤销","undo:","z"); native("重做","redo:","z",true)
        edit.split()
        native("剪切","cut:","x"); native("复制","copy:","c"); native("粘贴","paste:","v"); native("全选","selectAll:","a")
        edit.split(); edit.option("查找…",key:"f"){
            if let editor = c.current?.editor { editor.findText() } else { c.current?.grid.find() }
        }
        edit.option("查找当前结果…",key:"f",mods:[.command,.shift]){ c.current?.grid.find() }
        edit.option("下一个匹配单元格",key:"g"){ c.current?.grid.find(next:true) }
        let view = submenu("视图")
        view.option("显示或隐藏查看面板","sidebar.right",key:"i",mods:[.command,.option]){ c.toggleInspector() }
        view.option("调整连接栏宽度以适应对象名称"){ c.split.fitNames() }
        let q = submenu("查询")
        q.option("运行当前语句或所选内容",key:"\r"){ c.current?.run(false) }
        q.option("运行全部",key:"\r",mods:[.command,.shift]){ c.current?.run(true) }
        q.option("停止运行",key:"."){ c.current?.stop() }
        q.option("解释 SQL"){ c.current?.run(false,explain:true) }
        q.option("格式化 SQL",key:"f",mods:[.command,.option]){ c.current?.editor?.formatSQL() }
        q.split()
        q.option("补全字段和表名", key:" ", mods:[.control,.option]){ c.current?.editor?.requestCompletion() }
        let completion = q.option("按 Esc 补全字段与别名") { [weak q] in
            c.fieldCompletion.toggle()
            c.pages.forEach { $0.cancelFields() }
            q?.item(withTitle:"按 Esc 补全字段与别名")?.state = c.fieldCompletion ? .on : .off
        }
        completion.state = .on
        q.option("插入 SQL 片段…"){ c.insertSnippet() }
        q.option("将选区存为片段…"){ c.saveSelection() }
        q.split(); q.option("历史记录"){ c.showHistory() }
        q.option("刷新",key:"r"){ c.refresh() }
        c.installFavoritesMenu(submenu("收藏夹"))
        let win = submenu("窗口")
        win.option("最小化",key:"m"){ (NSApp.mainWindow ?? c.window).miniaturize(nil) }
        win.option("缩放"){ (NSApp.mainWindow ?? c.window).zoom(nil) }
        for (i,title) in [(-1,"上一个标签页"),(1,"下一个标签页")] {
            win.option(title,key:i == -1 ? "[":"]",mods:[.command,.shift]){
                if let current = c.current, let index = c.pages.firstIndex(where:{$0 === current}) {
                    c.activate(c.pages[(index + i + c.pages.count) % c.pages.count])
                }
            }
        }
        NSApp.windowsMenu = win; NSApp.mainMenu = bar
    }
}
#if TESTING
if CommandLine.arguments.count == 1 { try runTests(); exit(0) }
Store.base = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
#endif
let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.appearance = NSAppearance(named:.aqua)
app.run()
