import AppKit

final class ConnectionDialog: NSObject, NSWindowDelegate, NSTextFieldDelegate {
    static func present(_ existing: Profile?, completion: @escaping (Profile, String) -> Void) {
        let dialog = ConnectionDialog(existing)
        if let (profile, password) = dialog.show() { completion(profile, password) }
    }

    private let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 494, height: 430),
                                styleMask: [.titled, .closable], backing: .buffered, defer: false)
    private let original: Profile
    private let title: String
    private var output: (Profile, String)?
    private var testID: UUID?
    private let kind = popup(DBKind.allCases.map { $0.rawValue })
    private let environment = popup(["未标记", "开发", "测试", "正式"])
    private let name = input("留空使用主机名或文件名")
    private let host = input("主机名或 IP 地址")
    private let port = input()
    private let database = input()
    private let user = input("用户名")
    private let password = NSSecureTextField()
    private let file = input("选择现有文件或新建数据库")
    private let remember = NSButton(checkboxWithTitle: "将密码存入钥匙串", target: nil, action: nil)
    private let tls = NSButton(checkboxWithTitle: "要求 TLS 加密", target: nil, action: nil)
    private let readOnly = NSButton(checkboxWithTitle: "只读模式", target: nil, action: nil)
    private let server = column([], 10)
    private let local = column([], 10)
    private let content = column([], 0)
    private let status = textLabel("", 12, Ink.sub)
    private let spinner = NSProgressIndicator()
    private let test = NSButton(title: "测试连接", target: nil, action: nil)
    private let save = NSButton(title: "保存并连接", target: nil, action: nil)
    private var previousKind: DBKind
    private var loadedPassword: String?
    private var errorDetails: String?
    private lazy var detail = button("详情", "", Ink.blue) { [weak self] in
        if let message = self?.errorDetails { warn(message, "连接详情") }
    }

    private var selected: DBKind { DBKind.allCases[kind.indexOfSelectedItem] }
    private init(_ existing: Profile?) {
        original = existing ?? Profile()
        previousKind = original.kind
        title = existing == nil ? "新建连接" : "编辑连接"
        super.init()
        panel.title = title
        panel.delegate = self
        panel.isReleasedWhenClosed = false
        panel.isFloatingPanel = false
        panel.appearance = NSAppearance(named: .aqua)
        panel.backgroundColor = .white
        panel.titlebarAppearsTransparent = true
        panel.titleVisibility = .hidden
        panel.initialFirstResponder = name
        kind.selectItem(at: DBKind.allCases.firstIndex(of: original.kind) ?? 0)
        kind.controlSize = .regular
        kind.font = .systemFont(ofSize: 13)
        kind.target = self
        kind.action = #selector(changeKind)
        kind.flex()
        if let tag = original.environment { environment.selectItem(withTitle: tag) }
        environment.toolTip = "连接树和标签页会显示环境标记。只读模式需单独设置。"
        name.stringValue = original.name
        host.stringValue = original.host
        port.width(84).stringValue = String(original.port)
        user.stringValue = original.user
        password.height(25).flex()
        password.placeholderString = "可留空"
        if original.kind == .sqlite {
            file.stringValue = original.database
        } else {
            database.stringValue = original.database
            if original.savePassword {
                loadedPassword = Store.password(original.id)
                password.stringValue = loadedPassword ?? ""
                remember.state = .on
                if loadedPassword == nil { password.placeholderString = "未读到钥匙串密码，请重新输入" }
            }
        }
        tls.state = original.ssl ? .on : .off
        tls.toolTip = "要求传输加密，不校验服务器身份。未勾选时优先使用加密。"
        readOnly.state = original.readOnly ? .on : .off
        readOnly.toolTip = "减少误写风险。严格限制写入请使用数据库的只读账户。"
        for field in [name, host, port, user, password, database, file] { field.delegate = self }
        for option in [readOnly, tls] {
            option.target = self
            option.action = #selector(invalidateTest)
        }
        buildForm()
    }

    private func buildForm() {
        for entry in [
            formLine("主机", row([host, textLabel("端口", 13, Ink.sub), port], 10)),
            formLine("用户", user),
            formLine("密码", password),
            formLine("数据库", database),
            formLine("", row([remember, tls, space()], 14))
        ] { server.addArrangedSubview(entry) }
        let choose = NSButton(title: "选择…", target: self, action: #selector(chooseFile))
        let create = NSButton(title: "新建…", target: self, action: #selector(createFile))
        local.addArrangedSubview(formLine("数据库文件", row([file, choose, create], 5)))
        let cancel = NSButton(title: "取消", target: self, action: #selector(cancelDialog))
        cancel.keyEquivalent = "\u{1b}"
        save.keyEquivalent = "\r"
        save.target = self
        save.action = #selector(saveAndConnect)
        test.target = self
        test.action = #selector(testConnection)
        spinner.style = .spinning
        spinner.controlSize = .small
        spinner.isDisplayedWhenStopped = false
        status.flex()
        let heading = row([icon("externaldrive.connected.to.line.below", Ink.blue, 22),
                           textLabel(title, 19, Ink.dark, .semibold), space()], 10)
        let form = column([formLine("连接类型", kind), formLine("连接名", name), server, local,
                           formLine("环境", row([environment.width(120), separator(), readOnly, space()], 12))], 10)
        let message = row([spinner, status, detail], 6).height(28)
        let footer = row([test, space(), cancel, save], 10)
        for part in [heading, NSView().height(17), form, message, NSView().height(6), line(),
                     NSView().height(14), footer] { content.addArrangedSubview(part) }
        content.edgeInsets = .init(top: 5, left: 23, bottom: 19, right: 23)
        content.width(494)
        content.translatesAutoresizingMaskIntoConstraints = false
        let container = NSView()
        panel.contentView = container
        container.addSubview(content)
        // Leave the bottom unconstrained so fittingSize can follow the chosen driver.
        NSLayoutConstraint.activate([
            content.leadingAnchor.constraint(equalTo: container.leadingAnchor),
            content.topAnchor.constraint(equalTo: container.topAnchor)
        ])
        changeKind()
    }

    private func show() -> (Profile, String)? {
        panel.center()
        panel.makeKeyAndOrderFront(nil)
        NSApp.runModal(for: panel)
        testID = nil
        panel.orderOut(nil)
        return output
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool { cancelDialog(); return false }
    @objc private func cancelDialog() { NSApp.stopModal(withCode: .cancel) }

    @objc private func changeKind() {
        let k = selected
        if k != previousKind, k != .sqlite {
            if ["3306", "5432", "1433", ""].contains(port.stringValue) { port.stringValue = String(k.port) }
            if ["root", "postgres", ""].contains(user.stringValue) {
                user.stringValue = k == .sqlServer ? "" : k == .postgres ? "postgres" : "root"
            }
        }
        if k == .sqlServer {
            tls.state = .on
            tls.title = "加密并验证证书"
            tls.toolTip = "需要 Microsoft ODBC Driver 18 for SQL Server 和 unixODBC"
        } else {
            if previousKind == .sqlServer { tls.state = original.ssl ? .on : .off }
            tls.title = "要求 TLS 加密"
            tls.toolTip = "要求传输加密，不校验服务器身份。未勾选时优先使用加密。"
        }
        tls.isEnabled = k != .sqlServer
        previousKind = k
        database.placeholderString = k == .sqlServer ? "必填，使用 ODBC Driver 18" : k == .postgres ? "默认 postgres" : "可留空，连接后再选择"
        server.isHidden = k == .sqlite
        local.isHidden = k != .sqlite
        invalidateTest()
        panel.setContentSize(NSSize(width: 494, height: ceil(content.fittingSize.height)))
    }

    func controlTextDidChange(_ obj: Notification) { invalidateTest() }

    @objc private func invalidateTest() {
        testID = nil
        spinner.stopAnimation(nil)
        test.isEnabled = true
        save.isEnabled = true
        message("")
        // A saved password belongs to the original server and user.
        if selected != .sqlite, let secret = loadedPassword,
           selected != original.kind || host.stringValue != original.host ||
            port.stringValue != String(original.port) || user.stringValue != original.user {
            if secret == password.stringValue { password.stringValue = "" }
            loadedPassword = nil
        }
    }

    private func message(_ text: String, color: NSColor = Ink.sub, details: String? = nil) {
        errorDetails = details
        detail.isHidden = details == nil
        status.stringValue = text
        status.toolTip = details ?? text
        status.textColor = color
    }

    @objc private func chooseFile() {
        let open = NSOpenPanel()
        open.allowsMultipleSelection = false
        open.canChooseDirectories = false
        open.prompt = "选择"
        guard open.runModal() == .OK, let url = open.url else { return }
        file.stringValue = url.path
        invalidateTest()
    }

    @objc private func createFile() {
        let save = NSSavePanel()
        save.nameFieldStringValue = "database.sqlite"
        save.prompt = "创建"
        guard save.runModal() == .OK, let url = save.url else { return }
        guard !FileManager.default.fileExists(atPath: url.path) else {
            warn("请另选文件名，或使用「选择」打开已有数据库。", "文件已存在")
            return
        }
        do {
            // Reserve the path exclusively. A concurrent creator must never have
            // their database opened and its user_version changed.
            try Data().write(to: url, options: .withoutOverwriting)
            let p = Profile(kind: .sqlite, database: url.path)
            let db = try SQLiteConnection(p, create: true)
            defer { db.close() }
            _ = try db.run("PRAGMA user_version = 0", limit: 1)
            file.stringValue = url.path
            invalidateTest()
            message("已创建 " + url.lastPathComponent, color: Ink.green)
        } catch { warn(error.localizedDescription, "无法创建数据库") }
    }

    private func settings() throws -> (Profile, String) {
        func clean(_ field: NSTextField) -> String {
            field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        var p = Profile(id: original.id, name: clean(name), kind: selected)
        p.environment = environment.indexOfSelectedItem > 0 ? environment.titleOfSelectedItem : nil
        p.readOnly = readOnly.state == .on
        if p.kind == .sqlite {
            let path = (clean(file) as NSString).expandingTildeInPath
            guard path.hasPrefix("/"), FileManager.default.fileExists(atPath: path) else {
                throw DBError("请选择现有文件，或点「新建」创建数据库。")
            }
            p.database = path
            if p.name.isEmpty { p.name = URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent }
            return (p, "")
        }
        p.host = clean(host)
        p.user = clean(user)
        p.database = clean(database)
        if selected == .sqlServer && p.database.isEmpty { throw DBError("请填写要连接的 SQL Server 数据库名称。") }
        guard !p.host.isEmpty else { throw DBError("请填写主机名或 IP 地址。") }
        guard let number = Int(clean(port)), (1...65535).contains(number) else { throw DBError("端口必须为 1 到 65535。") }
        p.port = number
        guard !p.user.isEmpty else { throw DBError("请填写用户名。") }
        if p.name.isEmpty { p.name = p.host + ":" + String(number) }
        p.ssl = tls.state == .on
        p.savePassword = remember.state == .on && !password.stringValue.isEmpty
        return (p, password.stringValue)
    }

    @objc private func testConnection() {
        do {
            let (p, secret) = try settings()
            let id = UUID()
            testID = id
            test.isEnabled = false
            save.isEnabled = false
            spinner.startAnimation(nil)
            message("正在连接…")
            DispatchQueue.global(qos: .userInitiated).async { [weak self] in
                let started = ProcessInfo.processInfo.systemUptime
                let result = Result { () -> Int in
                    let db = try p.open(secret)
                    defer { db.close() }
                    _ = try db.run(p.kind == .sqlite ? "PRAGMA schema_version" : "SELECT 1", limit: 1)
                    return Int((ProcessInfo.processInfo.systemUptime - started) * 1000)
                }
                RunLoop.main.perform(inModes: [.modalPanel, .common]) { [weak self] in
                    guard let self, self.testID == id else { return }
                    self.invalidateTest()
                    switch result {
                    case .success(let ms): self.message("连接成功  ·  \(ms) ms", color: Ink.green)
                    case .failure(let e): self.message("连接失败  ·  " + e.localizedDescription,
                                                      color: .systemRed, details: e.localizedDescription)
                    }
                }
            }
        } catch { message(error.localizedDescription, color: .systemRed) }
    }

    @objc private func saveAndConnect() {
        do {
            let (p, secret) = try settings()
            if p.savePassword {
                if !original.savePassword || loadedPassword != secret {
                    try Store.setPassword(secret, id: p.id)
                }
            } else if original.savePassword {
                if (loadedPassword == nil || p.kind == .sqlite) && !ask("移除已保存的密码？", "保存后会尝试从钥匙串移除此连接的旧密码。", accept: "移除", destructive: true) { return }
                try Store.setPassword(nil, id: p.id)
            }
            output = (p, secret)
            NSApp.stopModal(withCode: .OK)
        } catch { message(error.localizedDescription, color: .systemRed) }
    }
}
