using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MyDBConsoleLite;

internal sealed class CodeEditor : RichTextBox
{
    private static readonly HashSet<string> Keywords = new("""
        ADD ALL ALTER ANALYZE AND ANY AS ASC ATTACH AUTO_INCREMENT AUTOINCREMENT BEGIN BETWEEN BIGINT
        BINARY BIT BLOB BOOL BOOLEAN BY BYTEA CALL CASCADE CASE CAST CHANGE CHAR CHARACTER CHARSET CHECK
        CLOB COLLATE COLLATION COLUMN COLUMNS COMMENT COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT
        CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER DATABASE DATABASES DATE DATETIME DECIMAL
        DECLARE DEFAULT DELETE DESC DESCRIBE DETACH DISTINCT DO DOUBLE DROP EACH ELSE END ENGINE ENUM ESCAPE
        EXCEPT EXECUTE EXISTS EXPLAIN FALSE FETCH FILTER FIRST FLOAT FLOAT4 FLOAT8 FOLLOWING FOR FOREIGN
        TOP FETCH OFFSET ROWS DATETIME2 UNIQUEIDENTIFIER BIT NVARCHAR UNLOGGED STRICT FROM FULL FUNCTION GENERATED GRANT GROUP HAVING IDENTITY IF IGNORE IN INDEX INDEXES INNER INSERT INT
        INT2 INT4 INT8 INTEGER INTERSECT INTERVAL INTO IS JOIN JSON JSONB KEY KEYS LAST LEFT LIKE ILIKE LIMIT
        LONGBLOB LONGTEXT MATCH MATERIALIZED MEDIUMINT MEDIUMTEXT MONEY NATURAL NO NOT NULL NULLS NUMBER
        NUMERIC NVARCHAR OF OFFSET ON ONLY OR ORDER OUTER OVER PARTITION PRAGMA PRECISION PRIMARY PROCEDURE
        RANGE REAL RECURSIVE REFERENCES REGEXP RELEASE RENAME REPLACE RESTRICT RETURNING RETURNS RIGHT
        ROLLBACK ROW ROWS SAVEPOINT SCHEMA SELECT SERIAL BIGSERIAL SET SHOW SMALLINT START STORED TABLE
        TABLES TABLESPACE TEMP TEMPORARY THEN TEXT TIME TIMESTAMP TIMESTAMPTZ TINYINT TO TRANSACTION TRIGGER
        TRUE TRUNCATE UNION UNIQUE UNSIGNED UPDATE USE USING UUID VACUUM VALUES VARBINARY VARCHAR VARCHAR2
        VARYING VIEW VIRTUAL WHEN WHERE WHILE WINDOW WITH WITHOUT YEAR ZONE
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Functions = new("""
        ABS AVG COALESCE CONCAT COUNT DATE_FORMAT DENSE_RANK FORMAT GROUP_CONCAT IFNULL JSON_EXTRACT
        LAG LEAD LENGTH LOWER MAX MIN NOW NULLIF RANK ROUND ROW_NUMBER STRFTIME SUBSTR SUBSTRING SUM TRIM UPPER
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private enum Kind { Word, Number, Literal, Identifier, Comment, Directive, Separator, Other }
    private readonly record struct Token(Kind Kind, int Start, int End);
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 125 };
    private readonly Font codeFont;
    private LineNumbers? gutter;
    private bool composing;
    private bool formatting;
    internal bool IsComposing => composing;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DbKind Dialect { get; set; } = DbKind.SQLite;

    public CodeEditor()
    {
        codeFont = new Font("Cascadia Mono", 10.5f);
        if (codeFont.Name != "Cascadia Mono")
        {
            codeFont.Dispose();
            codeFont = new Font("Consolas", 11f);
        }
        Font = codeFont;
        Disposed += (_, _) => codeFont.Dispose();
        BackColor = Color.White;
        ForeColor = PageStyle.Ink;
        BorderStyle = BorderStyle.None;
        DetectUrls = false;
        WordWrap = false;
        AcceptsTab = true;
        HideSelection = false;
        ScrollBars = RichTextBoxScrollBars.Both;
        MaxLength = int.MaxValue;
        refresh.Tick += (_, _) =>
        {
            refresh.Stop();
            if (!composing && Visible && IsHandleCreated && !IsDisposed && TextLength > 0)
            {
                if (MouseButtons != MouseButtons.None) { Schedule(); return; }
                try { Highlight(); }
                catch (COMException) { /* Leave plain text editable if RichEdit's TOM is unavailable. */ }
                catch (InvalidComObjectException) { /* The window handle was recreated. */ }
            }
        };
        TextChanged += (_, _) => { gutter?.Sync(); Schedule(); };
        VisibleChanged += (_, _) => { gutter?.Sync(); Schedule(); };
        HandleCreated += (_, _) => { gutter?.Sync(); Schedule(); };
        VScroll += (_, _) => { if (!formatting) gutter?.Invalidate(); Schedule(); };
        HScroll += (_, _) => Schedule();
        Resize += (_, _) => { gutter?.Invalidate(); Schedule(); };
    }

    internal Control CreateGutter() => gutter ??= new LineNumbers(this);

    // A separate, non-focusable margin leaves RichEdit's text, undo and IME state alone.
    // Use the native line layout so mixed Latin/CJK lines need not have equal heights.
    private sealed class LineNumbers : Control
    {
        private readonly CodeEditor editor;
        private int digits, count;
        private float zoom;
        private Font? labelFont;

        internal LineNumbers(CodeEditor editor)
        {
            this.editor = editor;
            Dock = DockStyle.Left;
            Width = 54;
            TabStop = false;
            BackColor = Color.White;
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, false);
            HandleCreated += (_, _) => Sync();
            DpiChangedAfterParent += (_, _) => { digits = 0; Sync(); };
        }

        internal void Sync()
        {
            if (!IsHandleCreated || !editor.IsHandleCreated || IsDisposed || editor.IsDisposed) return;
            count = (int)Native.Send(editor.Handle, Native.GetLineCount, 0, 0);
            int required = 3;
            for (int n = count; n >= 1000; n /= 10) required++;
            float scale = Math.Clamp(editor.ZoomFactor, 0.6f, 2f);
            if (scale != zoom || required != digits)
            {
                zoom = scale;
                digits = required;
                labelFont?.Dispose();
                labelFont = new Font(editor.codeFont.FontFamily, 9.5f * zoom);
                var text = TextRenderer.MeasureText(new string('8', digits), labelFont, Size.Empty, TextFormatFlags.NoPadding);
                Width = Math.Max(LogicalToDeviceUnits(54), text.Width + LogicalToDeviceUnits(32));
            }
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.MouseWheel && editor.IsHandleCreated)
            {
                m.Result = Native.Send(editor.Handle, m.Msg, m.WParam, m.LParam);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) editor.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (labelFont == null || !editor.IsHandleCreated || editor.IsDisposed) return;
            int first = Math.Max(0, (int)Native.Send(editor.Handle, Native.GetFirstVisibleLine, 0, 0));
            int active = editor.GetLineFromCharIndex(editor.SelectionStart);
            int edge = Width - LogicalToDeviceUnits(12);
            int right = edge - LogicalToDeviceUnits(10);
            using var pen = new Pen(PageStyle.Line);
            e.Graphics.DrawLine(pen, edge, 0, edge, Height);
            if (first >= count) return;
            int top = LineTop(first);
            int lineHeight = Math.Max(1, (int)Math.Ceiling(editor.codeFont.GetHeight(e.Graphics) * editor.ZoomFactor));
            int labelHeight = (int)Math.Ceiling(labelFont.GetHeight(e.Graphics));
            int lastBottom = int.MinValue;
            Span<char> number = stackalloc char[10];
            for (int line = first; line < count && top < editor.ClientSize.Height; line++)
            {
                int next = line + 1 < count ? LineTop(line + 1) : top + lineHeight;
                if (next <= top) next = top + lineHeight;
                if (top >= lastBottom || line == active)
                {
                    var bounds = new Rectangle(0, top, right, Math.Max(labelHeight, next - top));
                    (line + 1).TryFormat(number, out int length);
                    TextRenderer.DrawText(e.Graphics, number[..length], labelFont, bounds,
                        line == active ? PageStyle.Blue : PageStyle.Muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    lastBottom = top + labelHeight - 1;
                    if (line == active)
                    {
                        using var mark = new Pen(PageStyle.Blue, LogicalToDeviceUnits(2));
                        e.Graphics.DrawLine(mark, edge, top, edge, next - 1);
                    }
                }
                top = next;
            }
        }

        private int LineTop(int line)
        {
            int index = editor.GetFirstCharIndexFromLine(line);
            if (index < 0) return 0;
            // EM_POSFROMCHAR also accepts the caret after a trailing newline.
            Native.CharPosition(editor.Handle, Native.PosFromChar, out var point, index);
            return point.Y;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                editor.gutter = null;
                labelFont?.Dispose();
                labelFont = null;
            }
            base.Dispose(disposing);
        }
    }

    private void Schedule()
    {
        if (composing || formatting || !IsHandleCreated || !Visible || IsDisposed || Disposing) return;
        refresh.Stop();
        refresh.Start();
    }

    protected override void WndProc(ref Message m)
    {
        const int ImeStart = 0x10D, ImeEnd = 0x10E, PasteMessage = 0x302;
        if (m.Msg == ImeStart) composing = true;
        if (m.Msg == PasteMessage && !ReadOnly)
        {
            Paste(DataFormats.GetFormat(DataFormats.UnicodeText));
            return;
        }
        base.WndProc(ref m);
        if (m.Msg is Native.MouseWheel or Native.SetZoom) gutter?.Sync();
        if (m.Msg == ImeEnd)
        {
            composing = false;
            Schedule();
        }
    }

    protected override void OnSelectionChanged(EventArgs e)
    {
        if (!formatting)
        {
            gutter?.Invalidate();
            base.OnSelectionChanged(e);
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        if (!formatting) base.OnTextChanged(e);
    }

    // Keep the original RichEdit buffer, its scroll position and the user's undo/redo sequence.
    private void Highlight()
    {
        string sql = Text;
        int start = SelectionStart, length = SelectionLength;
        int first = Math.Max(0, GetCharIndexFromPosition(Point.Empty) - 1000);
        int bottom = GetCharIndexFromPosition(new Point(ClientSize.Width - 1, ClientSize.Height - 1));
        int last = Math.Min(sql.Length, Math.Min(first + 32000, bottom + 2000));
        if (last <= first) return;

        Native.GetOle(Handle, Native.GetOleInterface, 0, out var ole);
        var document = ole as Native.ITextDocument;
        bool suspended = false;
        try
        {
            suspended = document != null && document.Undo(Native.Suspend, out _) >= 0;
            if (!suspended && !ReadOnly) return;
            bool modified = Modified;
            var scroll = Point.Empty;
            Native.Scroll(Handle, Native.GetScrollPosition, 0, ref scroll);
            formatting = true;
            Native.Send(Handle, Native.SetRedraw, 0, 0);
            try
            {
                PaintSpan(first, last, PageStyle.Ink);
                var words = Keywords.GetAlternateLookup<ReadOnlySpan<char>>();
                var functions = Functions.GetAlternateLookup<ReadOnlySpan<char>>();
                foreach (var token in Scan(sql, Dialect))
                {
                    if (token.Start >= last) break;
                    if (token.End <= first) continue;
                    var span = sql.AsSpan(token.Start, token.End - token.Start);
                    Color color = token.Kind switch
                    {
                        Kind.Word when words.Contains(span) => PageStyle.Blue,
                        Kind.Word when functions.Contains(span) => Color.FromArgb(118, 68, 179),
                        Kind.Literal => Color.FromArgb(180, 48, 77),
                        Kind.Number => Color.FromArgb(3, 122, 106),
                        Kind.Comment or Kind.Directive => PageStyle.Muted,
                        _ => Color.Empty
                    };
                    if (!color.IsEmpty) PaintSpan(Math.Max(first, token.Start), Math.Min(last, token.End),
                        color, token.Kind == Kind.Word);
                }
            }
            finally
            {
                Select(start, length);
                Native.Scroll(Handle, Native.SetScrollPosition, 0, ref scroll);
                Modified = modified;
                formatting = false;
                Native.Send(Handle, Native.SetRedraw, 1, 0);
                Invalidate();
                gutter?.Invalidate();
            }
        }
        finally
        {
            if (suspended) document!.Undo(Native.Resume, out _);
            if (ole != null) Marshal.ReleaseComObject(ole);
        }
    }

    private void PaintSpan(int start, int end, Color color, bool bold = false)
    {
        Select(start, end - start);
        var style = new Native.CharFormat
        {
            Size = Marshal.SizeOf<Native.CharFormat>(),
            Mask = 0x40000001, // CFM_COLOR | CFM_BOLD
            Effects = bold ? 1 : 0,
            Color = ColorTranslator.ToWin32(color)
        };
        Native.Apply(Handle, Native.SetCharacterFormat, 1, ref style);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }

    // A confirmation aid. Permissions and read-only settings are enforced by the database.
    internal static (bool HasStatement, bool NeedsConfirmation) Inspect(string sql, DbKind dialect)
    {
        if (dialect == DbKind.SqlServer) return (!string.IsNullOrWhiteSpace(sql), !SqlServer.IsQuery(sql));
        bool first = true, any = false, show = false;
        foreach (var token in Scan(sql, dialect))
        {
            if (token.Kind == Kind.Comment) continue;
            if (token.Kind == Kind.Separator) { first = true; continue; }
            any = true;
            if (token.Kind == Kind.Directive) return (true, true);
            if (token.Kind == Kind.Word)
            {
                string word = sql[token.Start..token.End].ToUpperInvariant();
                if (first)
                {
                    if (word is not ("SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "WITH" or "VALUES"))
                        return (true, true);
                    show = word == "SHOW";
                }
                if (word == "CREATE" && !show) return (true, true);
                if (word is "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "INTO" or "ALTER"
                    or "DROP" or "TRUNCATE" or "CALL" or "EXECUTE" or "COPY" or "LOAD"
                    or "SETVAL" or "NEXTVAL" or "SET_CONFIG" or "LOAD_EXTENSION") return (true, true);
            }
            else if (first || (dialect == DbKind.MySql && sql.AsSpan(token.Start, token.End - token.Start).Contains('\\')))
                return (true, true);
            first = false;
        }
        return (any, false);
    }

    private static IEnumerable<Token> Scan(string text, DbKind dialect)
    {
        int i = 0, n = text.Length;
        char At(int index) => index < n ? text[index] : '\0';
        static bool Letter(char ch) => ch == '_' || char.IsLetter(ch);
        bool mysql = dialect == DbKind.MySql, pg = dialect == DbKind.PostgreSql;
        while (i < n)
        {
            int start = i;
            char c = text[i++], next = At(i);
            if (char.IsWhiteSpace(c)) continue;
            Kind kind;
            if (c == ';') kind = Kind.Separator;
            else if ((c == '-' && next == '-' && (!mysql || char.IsWhiteSpace(At(i + 1)))) || (mysql && c == '#'))
            {
                while (i < n && text[i] is not ('\r' or '\n')) i++;
                kind = Kind.Comment;
            }
            else if (c == '/' && next == '*')
            {
                i++;
                kind = mysql && (At(i) == '!' || (At(i) == 'M' && At(i + 1) == '!')) ? Kind.Directive : Kind.Comment;
                int depth = 1;
                while (i < n && depth > 0)
                {
                    if (text[i] == '*' && At(i + 1) == '/') { depth--; i += 2; }
                    else if ((pg || dialect == DbKind.SqlServer) && text[i] == '/' && At(i + 1) == '*') { depth++; i += 2; }
                    else i++;
                }
            }
            else if (c is '\'' or '"' || (c == '`' && !pg) || (c == '[' && dialect is DbKind.SQLite or DbKind.SqlServer))
            {
                char close = c == '[' ? ']' : c;
                bool escape = mysql || (pg && c == '\'' && start > 0 && text[start - 1] is 'e' or 'E');
                while (i < n)
                {
                    char current = text[i++];
                    if (current == close)
                    {
                        if (close == ']' && dialect == DbKind.SQLite || At(i) != close) break;
                        i++;
                    }
                    else if (escape && current == '\\' && i < n) i++;
                }
                kind = c == '\'' || (mysql && c == '"') ? Kind.Literal : Kind.Identifier;
            }
            else if (pg && c == '$' && (next == '$' || Letter(next)))
            {
                while (Letter(At(i)) || char.IsAsciiDigit(At(i))) i++;
                if (At(i) == '$')
                {
                    i++;
                    string tag = text[start..i];
                    int end = text.IndexOf(tag, i, StringComparison.Ordinal);
                    i = end < 0 ? n : end + tag.Length;
                    kind = Kind.Literal;
                }
                else kind = Kind.Other;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                if (c == '0' && next is 'x' or 'X')
                {
                    i++;
                    while (char.IsAsciiHexDigit(At(i))) i++;
                }
                else
                {
                    while (char.IsAsciiDigit(At(i))) i++;
                    if (c != '.' && At(i) == '.')
                    {
                        i++;
                        while (char.IsAsciiDigit(At(i))) i++;
                    }
                    if (At(i) is 'e' or 'E')
                    {
                        int k = i + 1;
                        if (At(k) is '+' or '-') k++;
                        if (char.IsAsciiDigit(At(k)))
                        {
                            i = k;
                            while (char.IsAsciiDigit(At(i))) i++;
                        }
                    }
                }
                kind = Kind.Number;
            }
            else if (Letter(c))
            {
                while (Letter(At(i)) || char.IsDigit(At(i)) || At(i) == '$') i++;
                kind = Kind.Word;
            }
            else kind = Kind.Other;
            yield return new Token(kind, start, i);
        }
    }

    private static class Native
    {
        internal const int Suspend = -9999995, Resume = -9999994;
        internal const int SetRedraw = 0x0B, GetScrollPosition = 0x04DD, SetScrollPosition = 0x04DE;
        internal const int SetCharacterFormat = 0x0444, GetOleInterface = 0x043C;
        internal const int GetLineCount = 0xBA, GetFirstVisibleLine = 0xCE, PosFromChar = 0x0426;
        internal const int MouseWheel = 0x020A, SetZoom = 0x04E1;

        // CHARFORMATW. Leave the font family and script unchanged for CJK input.
        [StructLayout(LayoutKind.Explicit, Size = 92)]
        internal struct CharFormat
        {
            [FieldOffset(0)] internal int Size;
            [FieldOffset(4)] internal int Mask;
            [FieldOffset(8)] internal int Effects;
            [FieldOffset(20)] internal int Color;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern nint GetOle(nint window, int message, nint param,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ole);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern nint Send(nint window, int message, nint param, nint value);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern nint Scroll(nint window, int message, nint param, ref Point point);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern nint CharPosition(nint window, int message, out Point point, nint index);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static extern nint Apply(nint window, int message, nint param, ref CharFormat format);

        // TOM's dual interface places Undo after the 15 members below. Only Undo is called.
        [ComImport, Guid("8CC497C0-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        internal interface ITextDocument
        {
            void GetName(); void GetSelection(); void GetStoryCount(); void GetStoryRanges();
            void GetSaved(); void SetSaved(); void GetDefaultTabStop(); void SetDefaultTabStop();
            void New(); void Open(); void Save(); void Freeze(); void Unfreeze();
            void BeginEditCollection(); void EndEditCollection();
            [PreserveSig] int Undo(int count, out int changed);
        }
    }
}
