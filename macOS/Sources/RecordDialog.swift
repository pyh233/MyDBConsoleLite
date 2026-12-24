import AppKit

private final class RecordPanel: NSPanel, NSWindowDelegate {
    private let warning = textLabel("", 12, .systemRed)
    private var check: (() -> String?)?

    init(title: String, subtitle: String, body: NSView, accept: String, multiline: Bool = false) {
        let box = NSRect(x: 0, y: 0, width: body.frame.width + 36, height: body.frame.height + 113)
        super.init(contentRect: box, styleMask: [.titled, .closable], backing: .buffered, defer: false)
        self.title = title
        isReleasedWhenClosed = false
        isFloatingPanel = false
        hidesOnDeactivate = false
        appearance = NSAppearance(named: .aqua)
        backgroundColor = .white
        delegate = self
        guard let contentView else { return }
        let heading = textLabel(subtitle, 12, Ink.sub)
        heading.toolTip = subtitle
        heading.frame = NSRect(x: 18, y: box.height - 32, width: box.width - 36, height: 18)
        contentView.addSubview(heading)
        body.setFrameOrigin(NSPoint(x: 18, y: 67))
        contentView.addSubview(body)

        let footer = NSView(frame: NSRect(x: 0, y: 0, width: box.width, height: 52)).bg(Ink.gray)
        contentView.addSubview(footer)
        contentView.addSubview(NSView(frame: NSRect(x: 0, y: 52, width: box.width, height: 1)).bg(Ink.line))
        let save = NSButton(title: accept, target: self, action: #selector(commit))
        save.bezelStyle = .rounded
        save.keyEquivalent = "\r"
        save.keyEquivalentModifierMask = multiline ? [.command] : []
        let cancel = NSButton(title: "取消", target: self, action: #selector(cancelOperation(_:)))
        cancel.bezelStyle = .rounded
        cancel.keyEquivalent = "\u{1b}"
        warning.frame = NSRect(x: 18, y: 16, width: box.width - 234, height: 20)
        cancel.frame = NSRect(x: box.width - 199, y: 9, width: 88, height: 34)
        save.frame = NSRect(x: box.width - 110, y: 9, width: 99, height: 34)
        footer.addSubview(warning)
        footer.addSubview(cancel)
        footer.addSubview(save)
    }

    func run(first: NSView?, validate: @escaping () -> String?) -> Bool {
        check = validate
        initialFirstResponder = first
        if let owner = NSApp.keyWindow {
            setFrameOrigin(NSPoint(x: owner.frame.midX - frame.width / 2, y: owner.frame.midY - frame.height / 2))
            if let screen = owner.screen { setFrame(constrainFrameRect(frame, to: screen), display: false) }
        } else { center() }
        defer { check = nil; orderOut(nil) }
        return NSApp.runModal(for: self) == .OK
    }

    @objc private func commit() {
        guard makeFirstResponder(nil) else { return }
        if let message = check?() {
            warning.stringValue = message
            warning.toolTip = message
            return
        }
        NSApp.stopModal(withCode: .OK)
    }

    override func cancelOperation(_ sender: Any?) { NSApp.stopModal(withCode: .cancel) }
    func windowShouldClose(_ sender: NSWindow) -> Bool { cancelOperation(nil); return false }
}

private final class RecordList: NSView {
    override var isFlipped: Bool { true }
}

private final class RecordInput: NSView, NSTextFieldDelegate {
    enum Mode: Int { case omitted, value, null }

    let field: Field
    let editor = NSTextField()
    let choice = NSPopUpButton(frame: .zero, pullsDown: false)
    private let expand = NSButton()
    private(set) var mode = Mode.omitted
    private(set) var value = ""
    private var locked: Bool { field.binary || field.generated }

    init(_ field: Field, index: Int, copy: [String?]?) {
        self.field = field
        super.init(frame: NSRect(x: 0, y: CGFloat(index * 54), width: 630, height: 54))
        autoresizingMask = [.width]
        bg(index.isMultiple(of: 2) ? .white : Ink.gray)
        addSubview(NSView(frame: NSRect(x: 0, y: 0, width: 630, height: 1)).bg(Ink.line))
        if field.pk {
            let key = icon("key.fill", Ink.amber, 12)
            key.frame = NSRect(x: 10, y: 27, width: 16, height: 18)
            key.toolTip = "主键"
            addSubview(key)
        }
        let name = textLabel(field.name, 13, Ink.dark, .medium)
        let start: CGFloat = field.pk ? 30 : 10
        name.frame = NSRect(x: start, y: 27, width: 174 - start, height: 18)
        name.toolTip = field.name
        addSubview(name)
        let type = textLabel([field.type, field.nullable ? "" : "非空"].filter { !$0.isEmpty }.joined(separator: " · "), 11, Ink.sub)
        type.frame = NSRect(x: 10, y: 8, width: 164, height: 16)
        type.toolTip = [field.type, field.extra].filter { !$0.isEmpty }.joined(separator: " · ")
        addSubview(type)

        choice.frame = NSRect(x: 182, y: 13, width: 102, height: 28)
        choice.addItems(withTitles: ["默认值", "指定值", "NULL"])
        choice.autoenablesItems = false
        choice.item(at: Mode.null.rawValue)?.isEnabled = field.nullable
        choice.target = self
        choice.action = #selector(chooseRecordMode)
        choice.setAccessibilityLabel(field.name + " 输入方式")
        addSubview(choice)

        editor.frame = NSRect(x: 291, y: 14, width: 289, height: 26)
        editor.autoresizingMask = [.width]
        editor.font = .systemFont(ofSize: 13)
        editor.bezelStyle = .roundedBezel
        editor.isAutomaticTextCompletionEnabled = false
        editor.cell?.usesSingleLineMode = true
        editor.cell?.isScrollable = true
        editor.delegate = self
        editor.setAccessibilityLabel(field.name)
        addSubview(editor)
        expand.image = symbol("arrow.up.left.and.arrow.down.right", Ink.sub, 12)
        expand.isBordered = false
        expand.frame = NSRect(x: 584, y: 14, width: 28, height: 26)
        expand.autoresizingMask = [.minXMargin]
        expand.target = self
        expand.action = #selector(expandValue)
        expand.toolTip = "多行编辑"
        addSubview(expand)

        if let copy, copy.indices.contains(index), !field.pk, !locked {
            if let source = copy[index] { value = source; mode = .value }
            else if field.nullable { mode = .null }
        }
        if locked {
            choice.isEnabled = false
            choice.item(at: 0)?.title = "只读"
        }
        refresh()
    }

    required init?(coder: NSCoder) { fatalError() }

    private func refresh() {
        choice.selectItem(at: mode.rawValue)
        editor.isEnabled = !locked && mode != .null
        expand.isEnabled = !locked
        editor.stringValue = mode == .value ? value : ""
        if locked { editor.placeholderString = field.generated ? "由数据库生成" : "不写入二进制内容" }
        else if mode == .null { editor.placeholderString = "NULL" }
        else if mode == .value { editor.placeholderString = "空字符串" }
        else { editor.placeholderString = field.defaultValue.map { "默认值  " + $0 } ?? "不写入此列" }
        editor.toolTip = editor.placeholderString
    }

    @objc private func chooseRecordMode() {
        mode = Mode(rawValue: choice.indexOfSelectedItem) ?? .omitted
        refresh()
        if mode == .value { window?.makeFirstResponder(editor) }
    }

    func controlTextDidChange(_ obj: Notification) {
        value = editor.stringValue
        mode = .value
        choice.selectItem(at: Mode.value.rawValue)
        editor.placeholderString = "空字符串"
    }

    @objc private func expandValue() {
        RecordDialog.edit(field, value: mode == .null ? nil : value) { [weak self] edited in
            guard let self else { return }
            self.mode = edited == nil ? .null : .value
            self.value = edited ?? ""
            self.refresh()
        }
    }
}

@MainActor
enum RecordDialog {
    private static func validate(_ field: Field, _ value: String?) -> String? {
        guard let value else { return field.nullable ? nil : "「\(field.name)」不能设为 NULL" }
        let type = field.type.lowercased().split { !$0.isLetter && !$0.isNumber }.first ?? ""
        let numeric = value.trimmingCharacters(in: .whitespacesAndNewlines)
        switch type {
        case "integer", "int", "smallint", "bigint", "tinyint", "mediumint", "int2", "int4", "int8", "serial", "bigserial":
            if numeric.range(of: "^[+-]?[0-9]+$", options: .regularExpression) == nil {
                return "请为「\(field.name)」输入整数"
            }
        case "decimal", "numeric", "float", "double", "real", "float4", "float8":
            if numeric.range(of: #"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$"#, options: .regularExpression) == nil {
                return "请为「\(field.name)」输入数值"
            }
        default: break
        }
        return nil
    }

    static func edit(_ field: Field, value: String?, completion: @escaping (String?) -> Void) {
        let locked = field.generated || field.binary
        let body = NSView(frame: NSRect(x: 0, y: 0, width: 528, height: 242))
        let scroll = NSScrollView(frame: NSRect(x: 0, y: 37, width: 528, height: 205))
        scroll.hasVerticalScroller = true
        scroll.borderType = .bezelBorder
        let editor = NSTextView(frame: scroll.contentView.bounds)
        editor.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        editor.isRichText = false
        editor.isAutomaticQuoteSubstitutionEnabled = false
        editor.isAutomaticDashSubstitutionEnabled = false
        editor.isAutomaticTextReplacementEnabled = false
        editor.isAutomaticSpellingCorrectionEnabled = false
        editor.textContainerInset = NSSize(width: 8, height: 8)
        editor.isVerticallyResizable = true
        editor.autoresizingMask = .width
        editor.textContainer?.widthTracksTextView = true
        editor.allowsUndo = true
        editor.string = value ?? ""
        editor.setAccessibilityLabel(field.name)
        scroll.documentView = editor
        body.addSubview(scroll)

        let toggle = Button(checkboxWithTitle: "设为 NULL", target: nil, action: nil)
        toggle.target = toggle
        toggle.action = #selector(Button.invoke)
        toggle.frame = NSRect(x: 0, y: 0, width: 120, height: 24)
        toggle.isEnabled = field.nullable && !locked
        toggle.state = value == nil && (field.nullable || locked) ? .on : .off
        toggle.handler = { [weak toggle, weak editor] in
            let enabled = toggle?.state == .off
            editor?.isEditable = enabled && !locked
            editor?.textColor = enabled ? Ink.dark : Ink.sub
            editor?.backgroundColor = enabled ? .white : Ink.gray
            if enabled && !locked { editor?.window?.makeFirstResponder(editor) }
        }
        toggle.handler?()
        body.addSubview(toggle)
        let hint = textLabel(locked ? "此字段只读" : "留空将写入空字符串    ⌘↩ 保存", 12, Ink.sub)
        hint.alignment = .right
        hint.frame = NSRect(x: 130, y: 3, width: 398, height: 18)
        body.addSubview(hint)
        let panel = RecordPanel(title: locked ? "查看单元格" : "编辑单元格",
                                subtitle: [field.name, field.type, field.pk ? "主键" : "", field.nullable ? "" : "非空"]
                                    .filter { !$0.isEmpty }.joined(separator: "   ·   "),
                                body: body, accept: locked ? "关闭" : "保存", multiline: !locked)
        func entered() -> String? { toggle.state == .on ? nil : editor.string }
        if panel.run(first: editor.isEditable ? editor : toggle, validate: { locked ? nil : validate(field, entered()) }), !locked {
            completion(entered())
        }
    }

    static func insert(_ fields: [Field], copy: [String?]?, completion: @escaping ([String: String?]) -> Void) {
        guard !fields.isEmpty else { warn("未找到可用字段。"); return }
        let views = fields.enumerated().map { RecordInput($1, index: $0, copy: copy) }
        let height = CGFloat(fields.count * 54)
        let visible = min(432, max(162, (NSApp.keyWindow?.screen?.visibleFrame.height ?? 750) - 235))
        let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: 632, height: min(visible, height) + 2))
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .bezelBorder
        let list = RecordList(frame: NSRect(x: 0, y: 0, width: scroll.contentSize.width, height: height))
        for view in views {
            view.frame.size.width = list.frame.width
            list.addSubview(view)
        }
        list.autoresizingMask = .width
        scroll.documentView = list
        let extra = copy == nil ? "" : "复制时默认跳过主键和只读字段。"
        let panel = RecordPanel(title: copy == nil ? "新增记录" : "复制记录",
                                subtitle: extra + "选择「默认值」将省略该列，直接输入即可指定值。",
                                body: scroll, accept: "插入记录")
        var result = [String: String?]()
        if panel.run(first: views.first { $0.editor.isEnabled }?.editor, validate: {
            result.removeAll()
            for input in views where input.mode != .omitted {
                let value = input.mode == .null ? nil : input.value
                if let error = validate(input.field, value) {
                    input.scrollToVisible(input.bounds)
                    input.editor.selectText(nil)
                    return error
                }
                result.updateValue(value, forKey: input.field.name)
            }
            return nil
        }) { completion(result) }
    }
}
