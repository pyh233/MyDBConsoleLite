using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MyDBConsoleLite;

internal sealed class ObjectTree : TreeView
{
    private static readonly Glyph[] kinds = [Glyph.None, Glyph.Offline, Glyph.Server, Glyph.Database,
        Glyph.Folder, Glyph.Views, Glyph.Queries, Glyph.Table, Glyph.View, Glyph.Query];

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr window, string name, string? classes);

    internal ObjectTree()
    {
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.None;
        BackColor = PageStyle.Light;
        ForeColor = PageStyle.Ink;
        ShowNodeToolTips = FullRowSelect = true;
        ShowLines = HideSelection = false;
        AccessibleName = "数据库连接和对象";
    }

    internal static void Decorate(TreeNode node, Glyph icon)
    {
        int index = Array.IndexOf(kinds, icon);
        node.ImageIndex = node.SelectedImageIndex = index;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Keep native expand buttons, horizontal scrolling, hit testing and keyboard navigation.
        if (!SystemInformation.HighContrast) SetWindowTheme(Handle, "Explorer", null);
        UpdateMetrics();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        int side = LogicalToDeviceUnits(17);
        if (ImageList?.ImageSize.Width != side)
        {
            var previous = ImageList;
            var list = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(side, side) };
            foreach (var glyph in kinds) list.Images.Add(Icons.Get(glyph));
            ImageList = list;
            previous?.Dispose();
        }
        // An odd native tree item height can recreate the handle (e.g. at 125%).
        int height = Math.Max(Font.Height + LogicalToDeviceUnits(8), LogicalToDeviceUnits(28));
        ItemHeight = (height + 1) & ~1;
        Indent = LogicalToDeviceUnits(17);
    }

    protected override void Dispose(bool disposing)
    {
        var icons = disposing ? ImageList : null;
        base.Dispose(disposing);
        icons?.Dispose();
    }
}

internal sealed class ObjectSearch : Panel
{
    internal ObjectSearch(TextBox text)
    {
        DoubleBuffered = ResizeRedraw = true;
        BackColor = PageStyle.Light;
        Height = 45;
        Dock = DockStyle.Top;
        Controls.Add(text);
        Layout += (_, _) =>
        {
            int x = LogicalToDeviceUnits(34);
            text.SetBounds(x, (Height - text.PreferredHeight) / 2,
                Math.Max(1, Width - x - LogicalToDeviceUnits(14)), text.PreferredHeight);
        };
        text.GotFocus += (_, _) => Invalidate();
        text.LostFocus += (_, _) => Invalidate();
        text.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Escape || text.TextLength == 0) return;
            text.Clear();
            e.SuppressKeyPress = true;
        };
        Click += (_, _) => text.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var bounds = ClientRectangle;
        bounds.Inflate(-LogicalToDeviceUnits(5), -LogicalToDeviceUnits(7));
        if (bounds.Width < 1 || bounds.Height < 1) return;
        int radius = LogicalToDeviceUnits(6), icon = LogicalToDeviceUnits(16);
        var corners = new Size(radius, radius);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(ContainsFocus ? PageStyle.Blue : Color.FromArgb(209, 219, 232));
        e.Graphics.FillRoundedRectangle(Brushes.White, bounds, corners);
        e.Graphics.DrawRoundedRectangle(border, bounds, corners);
        e.Graphics.DrawImage(Icons.Get(Glyph.Search), LogicalToDeviceUnits(13), (Height - icon) / 2, icon, icon);
    }
}

internal sealed partial class MainForm
{
    private sealed class WorkspaceTabs : TabControl
    {
        internal Action<Page>? RequestClose;
        private Page? pendingClose;

        internal WorkspaceTabs()
        {
            Dock = DockStyle.Fill;
            ShowToolTips = true;
            AccessibleName = "工作区标签页";
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(166, 35);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ScaleTabs();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ScaleTabs();
        }

        private void ScaleTabs() => ItemSize = new Size(LogicalToDeviceUnits(166),
            Math.Max(Font.Height + LogicalToDeviceUnits(12), LogicalToDeviceUnits(35)));

        private Rectangle CloseButton(Rectangle tab)
        {
            int side = LogicalToDeviceUnits(21);
            return new Rectangle(tab.Right - side - LogicalToDeviceUnits(5), tab.Y + (tab.Height - side) / 2, side, side);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= TabCount || TabPages[e.Index] is not Page page) return;
            bool active = SelectedIndex == e.Index, contrast = SystemInformation.HighContrast;
            var box = e.Bounds;
            Color background = active ? Color.White : Color.FromArgb(235, 240, 247);
            Color text = active ? PageStyle.Ink : PageStyle.Muted;
            if (contrast)
            {
                background = active ? SystemColors.Highlight : SystemColors.Window;
                text = active ? SystemColors.HighlightText : SystemColors.WindowText;
            }
            using var brush = new SolidBrush(background);
            e.Graphics.FillRectangle(brush, box);
            if (active)
            {
                using var accent = new SolidBrush(contrast ? text : PageStyle.Blue);
                e.Graphics.FillRectangle(accent, box.X, box.Y, box.Width, LogicalToDeviceUnits(3));
            }
            var icon = page.Body is QueryPage ? Glyph.Query : page.Target.Object?.IsView == true
                ? Glyph.View : page.Target.Group == "查询" ? Glyph.Queries : Glyph.Table;
            int side = LogicalToDeviceUnits(17), left = box.Left + LogicalToDeviceUnits(10);
            e.Graphics.DrawImage(Icons.Get(icon), left, box.Top + (box.Height - side) / 2, side, side);
            var close = CloseButton(GetTabRect(e.Index));
            var label = Rectangle.FromLTRB(left + side + LogicalToDeviceUnits(4), box.Y, close.Left, box.Bottom);
            TextRenderer.DrawText(e.Graphics, page.Text.Replace("&&", "&"), Font, label, text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            close.Inflate(-LogicalToDeviceUnits(6), -LogicalToDeviceUnits(6));
            using var pen = new Pen(contrast ? text : PageStyle.Muted, Math.Max(1, DeviceDpi / 76f));
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawLine(pen, close.Left, close.Top, close.Right, close.Bottom);
            e.Graphics.DrawLine(pen, close.Left, close.Bottom, close.Right, close.Top);
            e.Graphics.SmoothingMode = smoothing;
            if (Focused && active && ShowFocusCues) e.DrawFocusRectangle();
        }

        private Page? CloseTarget(Point point)
        {
            for (int i = 0; i < TabCount; i++)
                if (CloseButton(GetTabRect(i)).Contains(point)) return TabPages[i] as Page;
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            pendingClose = e.Button == MouseButtons.Left ? CloseTarget(e.Location) : null;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            var page = pendingClose;
            pendingClose = null;
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && page != null && !IsDisposed && CloseTarget(e.Location) == page)
                RequestClose?.Invoke(page);
        }

        protected override void OnControlRemoved(ControlEventArgs e)
        {
            if (e.Control == pendingClose) pendingClose = null;
            base.OnControlRemoved(e);
        }
    }
}
