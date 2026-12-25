import AppKit

private let sqlKeywords = Set("""
ADD ALL ALTER ANALYZE AND ANY AS ASC ATTACH AUTO_INCREMENT BEGIN BETWEEN BIGINT BINARY BIT BLOB BOOL BOOLEAN BY
CALL CASCADE CASE CAST CHANGE CHAR CHARACTER CHECK COLLATE COLUMN COMMENT COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT
CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP DATABASE DATABASES DATE DATETIME DECIMAL DECLARE DEFAULT DELETE DESC DESCRIBE
DETACH DISTINCT DO DOUBLE DROP EACH ELSE END ESCAPE EXCEPT EXECUTE EXISTS EXPLAIN FALSE FETCH FIRST FLOAT FOLLOWING
FOR FOREIGN FROM FULL FUNCTION GRANT GROUP HAVING IF IGNORE IN INDEX INNER INSERT INT INTEGER INTERSECT INTERVAL INTO IS
JOIN KEY KEYS LAST LEFT LIKE LIMIT MATCH NATURAL NO NOT NULL NULLS NUMERIC OF OFFSET ON ONLY OR ORDER OUTER OVER PARTITION
PRAGMA PRECISION PRIMARY PROCEDURE RANGE REAL RECURSIVE REFERENCES REGEXP RELEASE RENAME REPLACE RESTRICT RETURNING RIGHT
ROLLBACK ROW ROWS SAVEPOINT SCHEMA SELECT SERIAL SET SHOW SMALLINT START TABLE TABLES TEMP TEMPORARY THEN TEXT TIME
TIMESTAMP TINYINT TO TRANSACTION TRIGGER TRUE TRUNCATE UNION UNIQUE UNSIGNED UPDATE USE USING VACUUM VALUES VARCHAR VIEW
VIRTUAL WHEN WHERE WHILE WINDOW WITH WITHOUT YEAR
""".split(whereSeparator: { $0.isWhitespace }).map(String.init))

private let sqlFunctions = Set("""
ABS AVG COALESCE CONCAT COUNT DATE_FORMAT DENSE_RANK FORMAT GROUP_CONCAT IFNULL JSON_EXTRACT LAG LEAD LENGTH LOWER
MAX MIN NOW NULLIF RANK REPLACE ROUND ROW_NUMBER STRFTIME SUBSTR SUBSTRING SUM TRIM UPPER
""".split(whereSeparator: { $0.isWhitespace }).map(String.init))

// DDL uses extra dialect-specific words. Keep them out of the formatter so
// user identifiers that happen to match these words retain their spelling.
private let sqlHighlightWords = sqlKeywords.union(sqlFunctions).union("""
ACTION AFTER ALGORITHM ALWAYS ARRAY BEFORE BIGSERIAL BTREE BYTEA CASCADED CHARSET CLOB COLLATION COLUMNS COMMENTS
COMPRESSED CONCURRENTLY CURRENT_USER DEFERRABLE DEFERRED DEFINER DYNAMIC ENABLE END ENGINE ENUM EXCLUDE EXCLUDING
EXTENSION FILTER FIXED FULLTEXT GENERATED GEOMETRY GEOMETRYCOLLECTION GLOBAL HASH IDENTITY IMMEDIATE INCLUDING
INHERITS INITIALLY INSTEAD INT2 INT4 INT8 JSON JSONB LANGUAGE LINESTRING LOCAL LONGBLOB LONGTEXT MATERIALIZED
MEDIUMBLOB MEDIUMINT MEDIUMTEXT MONEY NATIONAL NCHAR NONE NUMBER NVARCHAR OPTION OWNER PARSER PARTIAL
POINT POLICY POLYGON RECORD REINDEX REPLICA RESTART RETURNS ROW_FORMAT RULE SECURITY SEQUENCE SIGNED SMALLSERIAL
SPATIAL STORED STRICT TABLESPACE TIMEZONE TIMESTAMPTZ TINYBLOB TINYTEXT UNLOGGED UUID VALID VARBINARY
DATETIME2 DATETIMEOFFSET UNIQUEIDENTIFIER ROWVERSION TOP EXEC VARCHAR2 VARYING VISIBLE WITHIN XML ZEROFILL ZONE
""".split(whereSeparator: { $0.isWhitespace }).map(String.init))

struct SQLToken {
    enum Kind { case word, string, quotedName, comment, numeric, punctuation, delimiter, directive }
    let kind: Kind
    let range: NSRange
    let word: String
}

/// UTF-16 keeps offsets identical to NSTextView selections, including non-BMP identifiers.
func lexSQL(_ source: String, dialect: DBKind? = nil, visit: (SQLToken) -> Void) {
    let data = Array(source.utf16)
    let n = data.count
    var i = 0
    var delimiter: [UInt16] = [59]
    func at(_ p: Int) -> UInt16 { p < n ? data[p] : 0 }
    func space(_ ch: UInt16) -> Bool { ch == 32 || (9...13).contains(ch) || ch == 0xFEFF }
    func digit(_ ch: UInt16) -> Bool { (48...57).contains(ch) }
    func letter(_ ch: UInt16) -> Bool {
        ch == 95 || ch > 127 || (65...90).contains(ch) || (97...122).contains(ch)
    }
    func matches(_ span: [UInt16], _ p: Int) -> Bool {
        guard data[p] == span[0], p <= n - span.count else { return false }
        return span.count == 1 || data[p..<(p + span.count)].elementsEqual(span)
    }
    while i < n {
        let start = i, c = data[i], next = at(i + 1)
        if space(c) { i += 1; continue }
        var kind: SQLToken.Kind = .punctuation
        var word = ""
        if matches(delimiter, i) {
            kind = .delimiter
            i += delimiter.count
        } else if (c == 45 && next == 45) || (c == 35 && next != 62 && next != 45) {
            kind = .comment
            while i < n && data[i] != 10 && data[i] != 13 { i += 1 }
        } else if c == 47 && next == 42 {
            kind = at(i + 2) == 33 ? .quotedName : .comment
            var depth = 1
            i += 2
            while i < n && depth > 0 {
                if data[i] == 42 && at(i + 1) == 47 { depth -= 1; i += 2 }
                else if data[i] == 47 && at(i + 1) == 42 { depth += 1; i += 2 }
                else { i += 1 }
            }
        } else if c == 39 || c == 34 || c == 96 || c == 91 {
            kind = c == 39 ? .string : .quotedName
            let close: UInt16 = c == 91 ? 93 : c
            i += 1
            while i < n {
                if data[i] == close {
                    i += 1
                    if at(i) != close { break }
                    i += 1
                } else if data[i] == 92 && c != 91 && dialect != .sqlite && i + 1 < n {
                    i += 2
                } else { i += 1 }
            }
        } else if c == 36 && (next == 36 || letter(next)) {
            i += 1
            while i < n && (letter(data[i]) || digit(data[i])) { i += 1 }
            if at(i) == 36 {
                kind = .string
                i += 1
                let tag = Array(data[start..<i])
                while i < n && !matches(tag, i) { i += 1 }
                i = min(i + tag.count, n)
            }
        } else if digit(c) || (c == 46 && digit(next)) {
            kind = .numeric
            if c == 48 && (next == 88 || next == 120) {
                i += 2
                while digit(at(i)) || (65...70).contains(at(i)) || (97...102).contains(at(i)) { i += 1 }
            } else {
                while digit(at(i)) { i += 1 }
                if at(i) == 46 {
                    i += 1
                    while digit(at(i)) { i += 1 }
                }
                if at(i) == 69 || at(i) == 101 {
                    var exponent = i + 1
                    if at(exponent) == 43 || at(exponent) == 45 { exponent += 1 }
                    if digit(at(exponent)) {
                        i = exponent + 1
                        while digit(at(i)) { i += 1 }
                    }
                }
            }
        } else if letter(c) {
            i += 1
            while i < n && (letter(data[i]) || digit(data[i]) || data[i] == 36) && !matches(delimiter, i) { i += 1 }
            word = String(decoding: data[start..<i], as: UTF16.self).uppercased()
            kind = .word
            if word == "DELIMITER" && (start == 0 || data[start - 1] == 10 || data[start - 1] == 13 || data[start - 1] == 32) {
                var line = start
                while line > 0 && (data[line - 1] == 32 || data[line - 1] == 9) { line -= 1 }
                if line == 0 || data[line - 1] == 10 || data[line - 1] == 13 {
                    var end = i
                    while end < n && data[end] != 10 && data[end] != 13 { end += 1 }
                    let sep = String(decoding: data[i..<end], as: UTF16.self).trimmingCharacters(in: .whitespaces)
                    if !sep.isEmpty && !sep.contains(where: { $0.isWhitespace }) {
                        delimiter = Array(sep.utf16)
                        i = end
                        kind = .directive
                    }
                }
            }
        } else {
            word = String(decoding: [c], as: UTF16.self)
            i += 1
        }
        visit(SQLToken(kind: kind, range: NSRange(location: start, length: i - start), word: word))
    }
}

private func sqlRanges(_ sql: String, dialect: DBKind?) -> [NSRange] {
    var ranges: [NSRange] = []
    var first: Int?, end = 0, hasCode = false
    var creates = false, trigger = false, depth = 0
    func finish() {
        if let first, hasCode { ranges.append(NSRange(location: first, length: end - first)) }
        first = nil
        hasCode = false
        creates = false
        trigger = false
        depth = 0
    }
    lexSQL(sql, dialect: dialect) { token in
        if token.kind == .directive || (token.kind == .delimiter && depth == 0) { finish(); return }
        if first == nil { first = token.range.location }
        end = NSMaxRange(token.range)
        if token.kind == .comment { return }
        if token.kind == .word {
            if !hasCode && token.word == "CREATE" { creates = true }
            else if creates && !trigger {
                if token.word == "TRIGGER" { trigger = true }
                else if !["TEMP", "TEMPORARY", "IF", "NOT", "EXISTS", "OR", "REPLACE"].contains(token.word) { creates = false }
            }
            if trigger {
                if token.word == "BEGIN" || (depth > 0 && token.word == "CASE") { depth += 1 }
                else if token.word == "END" { depth = max(0, depth - 1) }
            }
        }
        hasCode = true
    }
    finish()
    return ranges
}

func splitSQL(_ sql: String, dialect: DBKind? = nil) -> [String] {
    let source = sql as NSString
    return sqlRanges(sql, dialect: dialect).map { source.substring(with: $0) }
}

private func currentSQL(_ sql: String, at caret: Int, dialect: DBKind?) -> String {
    let raw = sql as NSString
    let ranges = sqlRanges(sql, dialect: dialect)
    var previous: NSRange?
    for range in ranges {
        if caret < range.location, let previous {
            // A cursor just after a semicolon still belongs to the preceding command.
            let gap = NSRange(location: NSMaxRange(previous), length: caret - NSMaxRange(previous))
            if raw.rangeOfCharacter(from: .newlines, options: [], range: gap).location == NSNotFound {
                return raw.substring(with: previous)
            }
        }
        if caret <= NSMaxRange(range) { return raw.substring(with: range) }
        previous = range
    }
    return previous.map { raw.substring(with: $0) } ?? ""
}

private func prettySQL(_ source: String, dialect: DBKind?) -> String {
    let raw = source as NSString
    var output = "", last = 0, nesting = 0, previous = "", lineBreak = false
    let main = Set(["SELECT", "FROM", "WHERE", "HAVING", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT", "VALUES", "RETURNING"])
    let sides = Set(["LEFT", "RIGHT", "FULL", "CROSS", "INNER", "NATURAL"])
    var tokens: [SQLToken] = []
    lexSQL(source, dialect: dialect) { tokens.append($0) }
    for (index, token) in tokens.enumerated() {
        let gap = raw.substring(with: NSRange(location: last, length: token.range.location - last))
        let value = raw.substring(with: token.range)
        let word = token.word
        let next = index + 1 < tokens.count ? tokens[index + 1].word : ""
        let inClause = main.contains(word) || (["GROUP", "ORDER"].contains(word) && next == "BY") ||
            (sides.contains(word) && ["OUTER", "JOIN"].contains(next)) ||
            (word == "JOIN" && !sides.contains(previous) && previous != "OUTER") || (word == "SET" && previous != "CHARACTER")
        let conjunction = (word == "AND" || word == "OR") && previous != "CREATE"
        let leadingNewline = token.kind == .comment && gap.contains(where: { $0.isNewline })
        if !output.isEmpty {
            if lineBreak || token.kind == .directive || leadingNewline { output += "\n" }
            else if nesting == 0 && inClause && previous != "UNION" && previous != "ALL" && previous != "AS" { output += "\n" }
            else if nesting == 0 && conjunction { output += "\n  " }
            else if !gap.isEmpty && ![",", ")", ";"].contains(value) && previous != "(" { output += " " }
            else if previous == "," { output += " " }
        }
        if word == "(" { nesting += 1 }
        if word == ")" { nesting = max(nesting - 1, 0) }
        output += token.kind == .word && sqlKeywords.contains(word) && previous != "." ? word : value
        lineBreak = token.kind == .directive || token.kind == .delimiter || (token.kind == .comment && !value.hasPrefix("/*"))
        previous = word
        last = NSMaxRange(token.range)
    }
    if source.last?.isNewline == true { output += "\n" }
    return output
}

private final class SQLTextView: NSTextView {
    weak var owner: SQLEditor?

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .control, .shift, .option])
        if (event.keyCode == 36 || event.keyCode == 76) && (modifiers == [.command] || modifiers == [.command, .shift]) {
            owner?.onRun?(modifiers.contains(.shift))
            return true
        }
        if event.charactersIgnoringModifiers == "/" && modifiers == [.command] {
            owner?.toggleComments()
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 && !hasMarkedText() {
            owner?.requestCompletion()
        } else {
            super.keyDown(with: event)
        }
    }
}

private final class SQLLineNumbers: NSView {
    override var isFlipped: Bool { true }
    weak var editor: NSTextView?
    private var lineOffsets = [0]
    private var active = 1

    func updateLines() {
        lineOffsets = [0]
        if let source = editor?.string {
            let units = source.utf16
            var prevCR = false
            for (index, value) in units.enumerated() {
                if value == 10 && prevCR { lineOffsets[lineOffsets.count - 1] = index + 1 }
                else if value == 10 || value == 13 { lineOffsets.append(index + 1) }
                prevCR = value == 13
            }
        }
        caretMoved()
        needsDisplay = true
    }

    private func number(_ offset: Int) -> Int {
        var low = 0, high = lineOffsets.count
        while low < high {
            let mid = (low + high) / 2
            if lineOffsets[mid] <= offset { low = mid + 1 }
            else { high = mid }
        }
        return low
    }

    func caretMoved() {
        let line = number(editor?.selectedRange().location ?? 0)
        if line != active { active = line; needsDisplay = true }
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor(calibratedWhite: 0.985, alpha: 1).setFill()
        bounds.fill()
        NSColor(calibratedWhite: 0.92, alpha: 1).setFill()
        NSRect(x: bounds.maxX - 1, y: 0, width: 1, height: bounds.height).fill()
        guard let view = editor, let layout = view.layoutManager, let container = view.textContainer else { return }
        let origin = view.textContainerOrigin
        let rect = view.visibleRect.offsetBy(dx: -origin.x, dy: -origin.y)
        let range = layout.glyphRange(forBoundingRect: rect, in: container)
        let font = NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        func label(_ line: Int, _ r: NSRect) {
            let s = String(line) as NSString
            let color = line == active ? NSColor.systemBlue : NSColor(calibratedWhite: 0.55, alpha: 1)
            let attrs: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: color]
            let size = s.size(withAttributes: attrs)
            let y = self.convert(NSPoint(x: 0, y: r.midY + origin.y), from: view).y - size.height / 2
            s.draw(at: NSPoint(x: bounds.maxX - 10 - size.width, y: y.rounded()), withAttributes: attrs)
        }
        layout.enumerateLineFragments(forGlyphRange: range) { line, _, _, glyphs, _ in
            let start = layout.characterIndexForGlyph(at: glyphs.location)
            let index = self.number(start)
            if index > 0 && self.lineOffsets[index - 1] == start {
                label(index, line)
            }
        }
        if layout.extraLineFragmentTextContainer != nil {
            label(lineOffsets.count, layout.extraLineFragmentRect)
        }
    }
}

final class SQLEditor: NSView, NSTextViewDelegate {
    var onRun: ((Bool) -> Void)?
    var dialect: DBKind?
    var onChange: (() -> Void)?
    var relations: (() -> [Relation])?
    var lookup: ((String, String?, @escaping ([String]) -> Void) -> Void)?
    private var fieldNames: [String] = []
    private var qualified = false
    private let editor = SQLTextView(frame: .zero)
    private let numbers = SQLLineNumbers()
    private let scroll = NSScrollView()
    private let editorFont = NSFont.monospacedSystemFont(ofSize: 14, weight: .regular)
    private let ink = SQLInk.text
    private var pending: DispatchWorkItem?
    private let editHistory = UndoManager()

    var text: String {
        get { editor.string }
        set {
            pending?.cancel()
            editor.string = newValue
            editHistory.removeAllActions()
            editor.setSelectedRange(NSRange(location: 0, length: 0))
            editor.scrollRangeToVisible(editor.selectedRange())
            numbers.updateLines()
            highlightSQL(editor, dialect: dialect)
        }
    }

    convenience init() { self.init(frame: .zero) }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        appearance = NSAppearance(named: .aqua)
        editHistory.levelsOfUndo = 100
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        scroll.autohidesScrollers = true
        scroll.backgroundColor = .white
        scroll.borderType = .noBorder
        editor.owner = self
        editor.isRichText = false
        editor.isAutomaticQuoteSubstitutionEnabled = false
        editor.isAutomaticDashSubstitutionEnabled = false
        editor.isAutomaticTextReplacementEnabled = false
        editor.isAutomaticSpellingCorrectionEnabled = false
        editor.isAutomaticLinkDetectionEnabled = false
        editor.isAutomaticTextCompletionEnabled = false
        editor.isContinuousSpellCheckingEnabled = false
        editor.isGrammarCheckingEnabled = false
        editor.allowsUndo = true
        editor.usesFindBar = true
        editor.isIncrementalSearchingEnabled = true
        editor.drawsBackground = true
        editor.backgroundColor = .white
        editor.textColor = ink
        editor.insertionPointColor = .systemBlue
        editor.font = editorFont
        editor.textContainerInset = NSSize(width: 6, height: 11)
        editor.minSize = .zero
        editor.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)
        editor.autoresizingMask = [.width]
        editor.isVerticallyResizable = true
        editor.isHorizontallyResizable = true
        editor.textContainer?.widthTracksTextView = false
        editor.textContainer?.containerSize = editor.maxSize
        let style = NSMutableParagraphStyle()
        style.minimumLineHeight = 21
        style.defaultTabInterval = ("    " as NSString).size(withAttributes: [.font: editorFont]).width
        style.tabStops = []
        editor.defaultParagraphStyle = style
        editor.typingAttributes = [.font: editorFont, .foregroundColor: ink, .paragraphStyle: style]
        editor.delegate = self
        numbers.editor = editor
        scroll.documentView = editor
        for view in [scroll, numbers] {
            addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
        }
        NSLayoutConstraint.activate([
            numbers.leadingAnchor.constraint(equalTo: leadingAnchor), numbers.topAnchor.constraint(equalTo: topAnchor),
            numbers.bottomAnchor.constraint(equalTo: bottomAnchor), numbers.widthAnchor.constraint(equalToConstant: 48),
            scroll.leadingAnchor.constraint(equalTo: numbers.trailingAnchor), scroll.topAnchor.constraint(equalTo: topAnchor),
            scroll.bottomAnchor.constraint(equalTo: bottomAnchor), scroll.trailingAnchor.constraint(equalTo: trailingAnchor)
        ])
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(scrolled), name: NSView.boundsDidChangeNotification, object: scroll.contentView)
        NotificationCenter.default.addObserver(self, selector: #selector(scrolled), name: NSView.frameDidChangeNotification, object: scroll.contentView)
    }

    required init?(coder: NSCoder) { fatalError("SQLEditor is programmatic") }

    override func layout() {
        super.layout()
        let size = scroll.contentSize
        guard size.width > 0, size.height > 0, editor.minSize != size else { return }
        editor.minSize = size
        editor.sizeToFit()
        numbers.needsDisplay = true
    }

    func undoManager(for view: NSTextView) -> UndoManager? { editHistory }

    @objc private func scrolled() { numbers.needsDisplay = true }

    func focus() { window?.makeFirstResponder(editor) }

    func selectedSQL(batch: Bool = false) -> String {
        let raw = text as NSString
        let selection = editor.selectedRange()
        if selection.length > 0 {
            // Even a whitespace-only selection must never expand to a statement or batch.
            return raw.substring(with: selection).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return batch ? text : currentSQL(text, at: selection.location, dialect: dialect)
    }

    var canFormat = true

    func formatSQL() {
        guard canFormat else { NSSound.beep(); return }
        let selection = editor.selectedRange()
        let raw = text as NSString
        let range = selection.length > 0 ? selection : NSRange(location: 0, length: raw.length)
        let source = raw.substring(with: range)
        let pretty = prettySQL(source, dialect: dialect)
        guard pretty != source else { return }
        editor.insertText(pretty, replacementRange: range)
        let length = (pretty as NSString).length
        let newRange = selection.length > 0 ? NSRange(location: range.location, length: length) :
            NSRange(location: min(selection.location, length), length: 0)
        editor.setSelectedRange(newRange)
        editor.scrollRangeToVisible(newRange)
        focus()
    }

    func insert(_ string: String) {
        focus()
        editor.insertText(string, replacementRange: editor.selectedRange())
    }

    func requestCompletion() {
        let range = editor.selectedRange()
        guard range.length == 0, text.utf8.count <= 65536, let lookup else { editor.complete(nil); return }
        let prefix = (text as NSString).substring(to: range.location)
        let suffix = prefix.suffix(260)
        let word = suffix.reversed().prefix { $0.isLetter || $0.isNumber || $0 == "_" }
        let left = suffix.dropLast(word.count)
        let qualifier = left.last == "." ? String(left.dropLast().reversed().prefix {
            $0.isLetter || $0.isNumber || $0 == "_"
        }.reversed()) : nil
        let source = text
        lookup(currentSQL(source, at: range.location, dialect: dialect), qualifier) { [weak self] fields in
            guard let self, self.window?.firstResponder === self.editor,
                  self.editor.selectedRange() == range, self.text == source else { return }
            self.fieldNames = fields
            self.qualified = qualifier != nil && !fields.isEmpty
            self.editor.complete(nil)
            self.fieldNames = []
            self.qualified = false
        }
    }

    var selectedText: String {
        (text as NSString).substring(with: editor.selectedRange())
    }

    func findText() {
        focus()
        let item = NSMenuItem()
        item.tag = NSTextFinder.Action.showFindInterface.rawValue
        editor.performTextFinderAction(item)
    }

    fileprivate func toggleComments() {
        let raw = text as NSString
        let linesRange = raw.lineRange(for: editor.selectedRange())
        let body = raw.substring(with: linesRange)
        var lines = body.components(separatedBy: "\n")
        let uncomment = lines.allSatisfy { line in
            let value = line.trimmingCharacters(in: .whitespacesAndNewlines)
            return value.isEmpty || value.hasPrefix("--")
        }
        for i in lines.indices {
            if lines[i].trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { continue }
            if uncomment, let pos = lines[i].range(of: "--") {
                let end = lines[i][pos.upperBound...].first == " " ? lines[i].index(after: pos.upperBound) : pos.upperBound
                lines[i].removeSubrange(pos.lowerBound..<end)
            } else { lines[i] = "-- " + lines[i] }
        }
        let updated = lines.joined(separator: "\n")
        editor.insertText(updated, replacementRange: linesRange)
        editor.setSelectedRange(NSRange(location: linesRange.location, length: (updated as NSString).length))
    }

    func textDidChange(_ notification: Notification) {
        numbers.updateLines()
        pending?.cancel()
        let work = DispatchWorkItem { [weak self] in
            if let self { highlightSQL(self.editor, dialect: self.dialect) }
        }
        pending = work
        // Let AppKit finish the current edit before updating text attributes.
        if (editor.textStorage?.length ?? 0) < 20_000 { DispatchQueue.main.async(execute: work) }
        else { DispatchQueue.main.asyncAfter(deadline: .now() + 0.08, execute: work) }
        onChange?()
    }

    func textViewDidChangeSelection(_ notification: Notification) { numbers.caretMoved() }

    func textView(_ textView: NSTextView, completions words: [String], forPartialWordRange charRange: NSRange, indexOfSelectedItem index: UnsafeMutablePointer<Int>?) -> [String] {
        let prefix = (textView.string as NSString).substring(with: charRange).lowercased()
        var values = [String](), seen = Set<String>()
        func add(_ value: String) {
            if value.lowercased().hasPrefix(prefix), seen.insert(value).inserted { values.append(value) }
        }
        for value in fieldNames { add(value) }
        if !qualified {
            for word in sqlKeywords.sorted() + sqlFunctions.sorted() { add(word) }
            for table in relations?() ?? [] {
                if values.count >= 512 { break }
                add(table.name)
            }
        }
        return values
    }
}

private enum SQLInk {
    static let text = NSColor(srgbRed: 0.19, green: 0.20, blue: 0.22, alpha: 1)
    static let keyword = NSColor(srgbRed: 0.00, green: 0.26, blue: 0.93, alpha: 1)
    static let string = NSColor(srgbRed: 0.84, green: 0.10, blue: 0.11, alpha: 1)
    static let number = NSColor(srgbRed: 0.00, green: 0.50, blue: 0.18, alpha: 1)
    static let comment = NSColor(srgbRed: 0.46, green: 0.48, blue: 0.51, alpha: 1)
}

private func applySQLStyle(_ text: NSMutableAttributedString, font: NSFont, dialect: DBKind? = nil) {
    let range = NSRange(location: 0, length: text.length)
    guard range.length > 0 else { return }
    // Font changes affect layout and must be applied to text storage. Preserve
    // the paragraph style, tab stops, and any attributes supplied by AppKit.
    text.beginEditing()
    defer { text.endEditing() }
    text.addAttributes([.font: font, .foregroundColor: SQLInk.text], range: range)
    let bold = NSFontManager.shared.convert(font, toHaveTrait: .boldFontMask)
    var qualifiedName = false
    lexSQL(text.string, dialect: dialect) { token in
        defer { qualifiedName = token.word == "." }
        let color: NSColor
        switch token.kind {
        case .comment: color = SQLInk.comment
        case .string: color = SQLInk.string
        case .numeric: color = SQLInk.number
        case .word where !qualifiedName && sqlHighlightWords.contains(token.word), .directive:
            text.addAttributes([.font: bold, .foregroundColor: SQLInk.keyword], range: token.range)
            return
        default: return
        }
        text.addAttribute(.foregroundColor, value: color, range: token.range)
    }
}

func attributedSQL(_ source: String, font: NSFont) -> NSAttributedString {
    let text = NSMutableAttributedString(string: source)
    applySQLStyle(text, font: font)
    return text
}

func highlightSQL(_ editor: NSTextView, dialect: DBKind? = nil) {
    guard !editor.hasMarkedText(), let text = editor.textStorage else { return }
    let current = editor.font ?? editor.typingAttributes[.font] as? NSFont
    let regular = NSFont.monospacedSystemFont(ofSize: current?.pointSize ?? 13, weight: .regular)
    // Bound the cost of re-lexing large user scripts on every keystroke.
    if !editor.isEditable || text.length <= 350_000 {
        applySQLStyle(text, font: regular, dialect: dialect)
    }
    editor.typingAttributes[.font] = regular
    editor.typingAttributes[.foregroundColor] = SQLInk.text
}
