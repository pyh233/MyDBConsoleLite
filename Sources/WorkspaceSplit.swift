import AppKit

/// A dedicated hit area keeps the scrollbar and divider independently draggable.
final class PaneDivider: NSView {
    static let thickness: CGFloat = 9
    var onBegin: (() -> Void)?
    var onDrag: ((CGFloat) -> Void)?
    var onEnd: (() -> Void)?
    var onReset: (() -> Void)?
    private var origin: CGFloat?
    private var hovered = false
    private var tracking: NSTrackingArea?

    override var mouseDownCanMoveWindow: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .resizeLeftRight) }
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let tracking { removeTrackingArea(tracking) }
        let area = NSTrackingArea(rect:.zero, options:[.mouseEnteredAndExited,.activeInKeyWindow,.inVisibleRect], owner:self)
        addTrackingArea(area)
        tracking = area
    }
    override func mouseEntered(with event:NSEvent) { hovered = true; needsDisplay = true }
    override func mouseExited(with event:NSEvent) { hovered = false; needsDisplay = true }
    override func mouseDown(with event:NSEvent) {
        if event.clickCount == 2 { onReset?(); return }
        origin = event.locationInWindow.x
        onBegin?()
        needsDisplay = true
    }
    override func mouseDragged(with event:NSEvent) {
        guard let origin else { return }
        onDrag?(event.locationInWindow.x - origin)
    }
    override func mouseUp(with event:NSEvent) {
        guard origin != nil else { return }
        origin = nil
        onEnd?()
        needsDisplay = true
    }
    override func draw(_ dirtyRect:NSRect) {
        let active = hovered || origin != nil
        (active ? Ink.blue.withAlphaComponent(0.10) : Ink.nav).setFill()
        bounds.fill()
        (active ? Ink.blue : Ink.line).setFill()
        NSRect(x:floor(bounds.midX),y:0,width:1,height:bounds.height).fill()
        (active ? Ink.blue : Ink.sub.withAlphaComponent(0.52)).setFill()
        NSBezierPath(roundedRect:NSRect(x:floor(bounds.midX)-1,y:floor(bounds.midY)-15,width:3,height:30),xRadius:1.5,yRadius:1.5).fill()
    }
}

final class WorkspaceSplit: NSView {
    let leftDivider = PaneDivider()
    let rightDivider = PaneDivider()
    private let left = NSView()
    private let right = NSView()
    private let leftMin: CGFloat = 176
    private let rightMin: CGFloat = 250
    private let workMin: CGFloat = 442
    private let defaultRight: CGFloat = 320
    private lazy var leftWidth = left.widthAnchor.constraint(equalToConstant:236)
    private lazy var rightWidth = right.widthAnchor.constraint(equalToConstant:defaultRight)
    private lazy var dividerWidth = rightDivider.widthAnchor.constraint(equalToConstant:0)
    private lazy var rightLimit = right.widthAnchor.constraint(greaterThanOrEqualToConstant:rightMin)
    private lazy var collapsed = right.widthAnchor.constraint(equalToConstant:0)
    private var dragStart: CGFloat = 0
    private(set) var isInspectorVisible = false
    var fitSidebar: (() -> CGFloat)?

    func install(_ sidebar:NSView, _ work:NSView) {
        left.fill(sidebar)
        let panels = [left, leftDivider, work, rightDivider, right]
        var previous = leadingAnchor
        for view in panels {
            addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
            NSLayoutConstraint.activate([
                view.leadingAnchor.constraint(equalTo:previous),
                view.topAnchor.constraint(equalTo:topAnchor),
                view.bottomAnchor.constraint(equalTo:bottomAnchor)
            ])
            previous = view.trailingAnchor
        }
        #if !TESTING
        let defaults = UserDefaults.standard
        if defaults.double(forKey:"sidebarWidth") >= leftMin { leftWidth.constant = defaults.double(forKey:"sidebarWidth") }
        if defaults.double(forKey:"inspectorWidth") >= rightMin { rightWidth.constant = defaults.double(forKey:"inspectorWidth") }
        #endif
        // Keep requested widths as soft constraints so both panels can shrink
        // in a small window and return to their chosen sizes when it expands.
        leftWidth.priority = .init(455)
        rightWidth.priority = .init(450)
        NSLayoutConstraint.activate([
            previous.constraint(equalTo:trailingAnchor),
            left.widthAnchor.constraint(greaterThanOrEqualToConstant:leftMin),
            work.widthAnchor.constraint(greaterThanOrEqualToConstant:workMin),
            leftDivider.widthAnchor.constraint(equalToConstant:PaneDivider.thickness),
            dividerWidth, leftWidth, collapsed
        ])
        leftDivider.toolTip = "拖动调整连接栏宽度，双击适应对象名称"
        rightDivider.toolTip = "拖动调整查看面板宽度，双击恢复默认宽度"
        leftDivider.onReset = { [weak self] in self?.fitNames() }
        rightDivider.onReset = { [weak self] in
            guard let self else { return }
            self.adjust(leftSide:false, width:self.defaultRight)
            self.remember(false)
        }
        for (divider, leftSide) in [(leftDivider,true),(rightDivider,false)] {
            divider.onBegin = { [weak self] in
                guard let self else { return }
                self.dragStart = (leftSide ? self.left : self.right).frame.width
            }
            divider.onDrag = { [weak self] delta in
                guard let self else { return }
                self.adjust(leftSide:leftSide,width:self.dragStart + (leftSide ? delta : -delta))
            }
            divider.onEnd = { [weak self] in self?.remember(leftSide) }
        }
    }

    func setInspector(_ view:NSView, visible:Bool) {
        guard visible != isInspectorVisible else { return }
        isInspectorVisible = visible
        if visible {
            collapsed.isActive = false
            dividerWidth.constant = PaneDivider.thickness
            NSLayoutConstraint.activate([rightLimit, rightWidth])
            right.fill(view)
        } else {
            view.removeFromSuperview()
            NSLayoutConstraint.deactivate([rightLimit, rightWidth])
            dividerWidth.constant = 0
            collapsed.isActive = true
        }
        rightDivider.isHidden = !visible
    }

    func fitNames() {
        adjust(leftSide:true,width:fitSidebar?() ?? 236)
        remember(true)
    }
    private func adjust(leftSide:Bool,width:CGFloat) {
        let room = bounds.width - workMin - PaneDivider.thickness - dividerWidth.constant
        let limit = room - (leftSide ? (isInspectorVisible ? rightMin : 0) : leftMin)
        let target = leftSide ? leftWidth : rightWidth
        leftWidth.priority = .init(leftSide ? 455 : 450)
        rightWidth.priority = .init(leftSide ? 450 : 455)
        target.constant = max(leftSide ? leftMin : rightMin,min(limit,width.rounded()))
        layoutSubtreeIfNeeded()
    }
    private func remember(_ leftSide:Bool) {
        #if !TESTING
        UserDefaults.standard.set((leftSide ? leftWidth : rightWidth).constant,forKey:leftSide ? "sidebarWidth":"inspectorWidth")
        #endif
    }
}
