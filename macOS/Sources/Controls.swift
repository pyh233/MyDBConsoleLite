import AppKit

enum Ink {
    static let blue = NSColor(red:0.09, green:0.41, blue:0.85, alpha:1)
    static let teal = NSColor(red:0.04, green:0.58, blue:0.56, alpha:1)
    static let green = NSColor(red:0.06, green:0.61, blue:0.35, alpha:1)
    static let amber = NSColor(red:0.90, green:0.54, blue:0.13, alpha:1)
    static let dark = NSColor(red:0.15, green:0.19, blue:0.26, alpha:1)
    static let sub = NSColor(red:0.39, green:0.45, blue:0.53, alpha:1)
    static let line = NSColor(red:0.85, green:0.87, blue:0.90, alpha:1)
    static let nav = NSColor(red:0.954, green:0.964, blue:0.979, alpha:1)
    static let gray = NSColor(red:0.974, green:0.979, blue:0.988, alpha:1)
    static let tab = NSColor(red:0.916, green:0.932, blue:0.955, alpha:1)
}
extension NSView {
    @discardableResult func bg(_ color:NSColor, radius:CGFloat = 0) -> Self {
        wantsLayer = true; layer?.backgroundColor = color.cgColor; layer?.cornerRadius = radius; return self
    }
    @discardableResult func width(_ n:CGFloat) -> Self { widthAnchor.constraint(equalToConstant:n).isActive = true; return self }
    @discardableResult func height(_ n:CGFloat) -> Self { heightAnchor.constraint(equalToConstant:n).isActive = true; return self }
    func fill(_ child:NSView, pad:CGFloat = 0) {
        addSubview(child); child.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([child.topAnchor.constraint(equalTo:topAnchor,constant:pad),
            child.leadingAnchor.constraint(equalTo:leadingAnchor,constant:pad),
            child.trailingAnchor.constraint(equalTo:trailingAnchor,constant:-pad),
            child.bottomAnchor.constraint(equalTo:bottomAnchor,constant:-pad)])
    }
    @discardableResult func flex(_ axis:NSLayoutConstraint.Orientation = .horizontal) -> Self {
        setContentHuggingPriority(.init(10), for:axis); setContentCompressionResistancePriority(.init(15),for:axis); return self
    }
}
func line() -> NSView { NSView().height(1).bg(Ink.line) }
func separator(_ h:CGFloat = 17) -> NSView { NSView().width(1).height(h).bg(Ink.line) }
func space() -> NSView { NSView().flex() }
func textLabel(_ value:String, _ size:CGFloat = 13, _ color:NSColor = Ink.dark, _ weight:NSFont.Weight = .regular) -> NSTextField {
    let t = NSTextField(labelWithString:value)
    t.font = .systemFont(ofSize:size,weight:weight); t.textColor = color
    t.lineBreakMode = .byTruncatingTail
    return t
}
func stack(_ children:[NSView], _ vertical:Bool, _ gap:CGFloat, _ pad:CGFloat = 0) -> NSStackView {
    let s = NSStackView(views:children)
    s.orientation = vertical ? .vertical : .horizontal
    s.alignment = vertical ? .width : .centerY
    s.spacing = gap; s.edgeInsets = .init(top:0,left:pad,bottom:0,right:pad)
    s.detachesHiddenViews = true
    return s
}
func column(_ children:[NSView], _ gap:CGFloat = 0) -> NSStackView { stack(children,true,gap) }
func row(_ children:[NSView], _ gap:CGFloat = 8, _ pad:CGFloat = 0) -> NSStackView { stack(children,false,gap,pad) }
func symbol(_ name:String,_ color:NSColor,_ size:CGFloat = 14, _ weight:NSFont.Weight = .medium) -> NSImage? {
    let cfg = NSImage.SymbolConfiguration(pointSize:size,weight:weight).applying(.init(paletteColors:[color]))
    return NSImage(systemSymbolName:name,accessibilityDescription:nil)?.withSymbolConfiguration(cfg)
}
func icon(_ name:String,_ color:NSColor = Ink.blue,_ size:CGFloat = 14) -> NSImageView {
    let i = NSImageView()
    i.image = symbol(name,color,size)
    return i
}
final class Button: NSButton {
    var handler: (() -> Void)?
    override func draw(_ dirtyRect: NSRect) {
        guard imagePosition == .imageAbove, let image else { super.draw(dirtyRect); return }
        let r = NSRect(x:floor((bounds.width-image.size.width)/2),y:floor(17-image.size.height/2),
                       width:image.size.width,height:image.size.height)
        image.draw(in:r,from:.zero,operation:.sourceOver,fraction:isHighlighted ? 0.5 : 1,respectFlipped:true,hints:nil)
        let style = NSMutableParagraphStyle()
        style.alignment = .center
        (title as NSString).draw(in:NSRect(x:0,y:32,width:bounds.width,height:18),withAttributes:[.font: NSFont.systemFont(ofSize:12,weight:.medium),.foregroundColor:Ink.dark,.paragraphStyle:style])
    }
    @objc func invoke() { handler?() }
    override var alignmentRectInsets:NSEdgeInsets {
        imagePosition == .imageAbove ? NSEdgeInsetsZero : super.alignmentRectInsets
    }
    private var hover: NSTrackingArea?
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hover { removeTrackingArea(hover) }
        let area = NSTrackingArea(rect:.zero,options:[.mouseEnteredAndExited,.activeInKeyWindow,.inVisibleRect],owner:self)
        addTrackingArea(area); hover = area
    }
    override func mouseEntered(with event:NSEvent) { if isEnabled { layer?.backgroundColor = NSColor.black.withAlphaComponent(0.055).cgColor } }
    override func mouseExited(with event:NSEvent) { layer?.backgroundColor = nil }
}
func button(_ title:String, _ image:String = "", _ color:NSColor = Ink.sub, big:Bool = false, tip:String? = nil, _ action:@escaping ()->Void) -> Button {
    let b = Button(frame:.zero)
    b.target = b; b.action = #selector(Button.invoke)
    b.isBordered = false; b.bezelStyle = .regularSquare; b.setButtonType(.momentaryChange)
    b.font = .systemFont(ofSize:big ? 11.5:12.5,weight:.medium)
    b.title = title; b.toolTip = tip ?? (title.isEmpty ? nil : title); b.contentTintColor = nil
    if !image.isEmpty {
        b.image = symbol(image,color,big ? 21:14)
        b.imagePosition = title.isEmpty ? .imageOnly : (big ? .imageAbove:.imageLeading)
        b.imageHugsTitle = true
    }
    b.handler = action; b.wantsLayer = true; b.layer?.cornerRadius = 5
    b.height(big ? 52:26)
    if big { b.width(title.count >= 4 ? 70:54) }
    else if title.isEmpty { b.width(25) }
    else { b.width(ceil((title as NSString).size(withAttributes:[.font:b.font!]).width) + (image.isEmpty ? 12:31)) }
    b.setAccessibilityLabel(tip ?? title)
    return b
}
final class ActionItem: NSMenuItem {
    var handler:(()->Void)?
    @objc func invoke() { handler?() }
}
extension NSMenu {
    @discardableResult func option(_ title:String, _ image:String = "", key:String = "", mods:NSEvent.ModifierFlags = .command, _ action:@escaping ()->Void) -> NSMenuItem {
        let item = ActionItem(title:title,action:#selector(ActionItem.invoke),keyEquivalent:key)
        item.target = item; item.handler = action; item.keyEquivalentModifierMask = mods
        if !image.isEmpty { item.image = symbol(image,Ink.sub) }
        addItem(item)
        return item
    }
    func split() { addItem(.separator()) }
}
func ask(_ title:String, _ info:String, accept:String = "确定", destructive:Bool = false, accessory:NSView? = nil) -> Bool {
    let alert = NSAlert()
    alert.messageText = title; alert.informativeText = info
    alert.addButton(withTitle:accept).hasDestructiveAction = destructive
    alert.addButton(withTitle:"取消")
    if let accessory { alert.accessoryView = accessory; alert.window.initialFirstResponder = accessory }
    return alert.runModal() == .alertFirstButtonReturn
}
func warn(_ reason:String,_ title:String = "操作未完成") {
    let a = NSAlert(); a.messageText = title; a.informativeText = reason; a.addButton(withTitle:"好"); a.runModal()
}
func prompt(_ title:String,_ info:String = "",_ value:String = "", secret:Bool = false) -> String? {
    let field:NSTextField = secret ? NSSecureTextField() : NSTextField()
    field.frame = NSRect(x:0,y:0,width:330,height:26)
    field.stringValue = value; field.selectText(nil)
    return ask(title,info,accessory:field) ? field.stringValue : nil
}
func clipboard(_ value:String) { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(value,forType:.string) }
func input(_ hint:String = "") -> NSTextField {
    let f = NSTextField(); f.placeholderString = hint; f.height(25); f.lineBreakMode = .byTruncatingTail
    f.cell?.isScrollable = true; return f.flex()
}
func popup(_ items:[String]) -> NSPopUpButton {
    let b = NSPopUpButton(frame:.zero,pullsDown:false); b.addItems(withTitles:items); b.controlSize = .small; b.font = .systemFont(ofSize:12)
    return b
}
func formLine(_ label:String,_ view:NSView) -> NSView {
    let t = textLabel(label,13,Ink.sub).width(77); t.alignment = .right
    return row([t,view],12).height(28)
}

// The work area can narrow when both sidebars are open. Keep all commands
// reachable without making the sidebar dividers depend on the toolbar width.
private final class ToolbarScroll: NSScrollView {
    var resized: ((CGFloat) -> Void)?
    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        if newSize.width > 0 { resized?(newSize.width) }
    }
}

func toolbarScroller(_ content:NSView, height:CGFloat, minWidth:CGFloat,
                     buttons:[Button] = [], compactWidth:CGFloat = 442,
                     compact:((Bool) -> Void)? = nil) -> NSView {
    let scroll = ToolbarScroll().height(height)
    scroll.backgroundColor = .white
    scroll.hasHorizontalScroller = true
    scroll.autohidesScrollers = true
    scroll.horizontalScroller?.controlSize = .mini
    scroll.verticalScrollElasticity = .none
    scroll.horizontalScrollElasticity = .none
    scroll.documentView = content
    content.translatesAutoresizingMaskIntoConstraints = false
    let clip = scroll.contentView
    let floorWidth = content.widthAnchor.constraint(greaterThanOrEqualToConstant:minWidth)
    if !buttons.isEmpty {
        let sizes = buttons.compactMap { button -> (Button,NSLayoutConstraint,CGFloat)? in
            guard let width = button.constraints.first(where:{ $0.firstAttribute == .width && $0.secondItem == nil }) else { return nil }
            return (button,width,width.constant)
        }
        var isCompact = false
        scroll.resized = { width in
            guard (width < minWidth) != isCompact else { return }
            isCompact = width < minWidth
            for (button, constraint, normal) in sizes {
                button.imagePosition = isCompact ? .imageOnly : .imageLeading
                constraint.constant = isCompact ? 25 : normal
            }
            floorWidth.constant = isCompact ? compactWidth : minWidth
            compact?(isCompact)
        }
    }
    let fit = content.widthAnchor.constraint(equalTo:clip.widthAnchor)
    fit.priority = .defaultLow
    NSLayoutConstraint.activate([
        content.leadingAnchor.constraint(equalTo:clip.leadingAnchor),
        content.topAnchor.constraint(equalTo:clip.topAnchor),
        content.heightAnchor.constraint(equalTo:clip.heightAnchor),
        content.widthAnchor.constraint(greaterThanOrEqualTo:clip.widthAnchor),
        floorWidth, fit
    ])
    return scroll
}
