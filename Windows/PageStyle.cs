using System.Drawing.Drawing2D;

namespace MyDBConsoleLite;

internal static class PageStyle
{
    internal static readonly Color Ink = Color.FromArgb(32, 48, 68);
    internal static readonly Color Muted = Color.FromArgb(88, 106, 129);
    internal static readonly Color Blue = Color.FromArgb(28, 101, 208);
    internal static readonly Color Green = Color.FromArgb(13, 126, 83);
    internal static readonly Color Red = Color.FromArgb(189, 53, 59);
    internal static readonly Color Line = Color.FromArgb(221, 228, 237);
    internal static readonly Color Light = Color.FromArgb(245, 248, 252);

    internal static readonly Color Selection = Color.FromArgb(220, 235, 255);
    internal static readonly Color Hover = Color.FromArgb(232, 240, 251);

    internal static string Label(Profile p) =>
        string.IsNullOrWhiteSpace(p.Environment) ? p.Name : $"[{p.Environment}] {p.Name}";

    internal static Color Tint(Profile p, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(p.Environment)) return fallback;
        if (p.EnvironmentColor is { Length: 7 } hex && hex[0] == '#' && hex.Skip(1).All(Uri.IsHexDigit))
        {
            Color color = ColorTranslator.FromHtml(hex);
            return color.GetBrightness() > 0.72f ? ControlPaint.Dark(color) : color;
        }
        return p.Environment switch { "正式" => Red, "测试" => Color.FromArgb(172, 99, 8), "开发" => Green, _ => Blue };
    }

    internal static ContextMenuStrip PopupMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) =>
        {
            // WinForms still needs the handle after Closed and dispatches the item's
            // Click next. Queue disposal on the menu itself: the tab may be gone.
            if (menu.IsHandleCreated && !menu.IsDisposed && !menu.Disposing)
                menu.BeginInvoke(new Action(menu.Dispose));
        };
        return menu;
    }

    internal static ToolStrip Bar(params ToolStripItem[] items) => new(items)
    {
        Dock = DockStyle.Top,
        GripStyle = ToolStripGripStyle.Hidden,
        BackColor = Color.White,
        ForeColor = Ink,
        Padding = new Padding(7, 4, 7, 4),
        Renderer = new BarRenderer(),
        TabStop = true
    };

    internal static ToolStrip MainBar(params ToolStripItem[] items)
    {
        foreach (var item in items)
        {
            if (item is ToolStripSeparator) continue;
            item.TextImageRelation = TextImageRelation.ImageAboveText;
            item.TextAlign = ContentAlignment.MiddleCenter;
            item.ForeColor = Ink;
            item.Margin = new Padding(1, 1, 1, 2);
            item.Padding = new Padding(9, 4, 9, 4);
        }
        var bar = Bar(items);
        bar.BackColor = Color.FromArgb(249, 251, 254);
        void ScaleIcons()
        {
            int size = bar.LogicalToDeviceUnits(22);
            bar.ImageScalingSize = new Size(size, size);
        }
        bar.HandleCreated += (_, _) => ScaleIcons();
        bar.DpiChangedAfterParent += (_, _) => ScaleIcons();
        return bar;
    }

    private sealed class ExecuteButton(string title) : ToolStripButton(title);

    internal static ToolStripButton Button(string title, string tip, Color color, Glyph icon = Glyph.None)
    {
        bool execute = icon == Glyph.Run;
        var item = execute ? new ExecuteButton(title) : new ToolStripButton(title);
        item.ForeColor = execute ? Color.White : color == Blue ? Ink : color;
        item.DisplayStyle = icon == Glyph.None ? ToolStripItemDisplayStyle.Text : ToolStripItemDisplayStyle.ImageAndText;
        if (icon != Glyph.None) item.Image = Icons.Get(icon);
        item.ToolTipText = tip;
        item.Padding = new Padding(execute ? 10 : 6, 3, execute ? 10 : 6, 3);
        item.Margin = new Padding(1, 1, 1, 2);
        return item;
    }

    internal static ToolStripComboBox Picker(int width, params string[] options)
    {
        var picker = new ToolStripComboBox
        {
            AutoSize = false, Width = width, ForeColor = Ink, BackColor = Color.White,
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat
        };
        picker.Items.AddRange(options);
        if (options.Length > 0) picker.SelectedIndex = 0;
        return picker;
    }

    internal static void StyleButton(Button button, bool primary = false)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.FlatAppearance.BorderColor = primary ? Blue : Line;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(21, 88, 187) : Hover;
        button.BackColor = primary ? Blue : Color.White;
        button.ForeColor = primary ? Color.White : Ink;
        button.Padding = new Padding(5, 1, 5, 1);
    }

    internal sealed class InfoLabel : ToolStripLabel
    {
        public override Size GetPreferredSize(Size constrainingSize)
        {
            Size size = base.GetPreferredSize(constrainingSize);
            if (Owner == null) return size;
            int available = Owner.Width - Owner.Padding.Horizontal - Margin.Horizontal - 4;
            foreach (ToolStripItem item in Owner.Items)
                if (item != this && item.Available) available -= item.Width + item.Margin.Horizontal;
            int minimum = Owner.LogicalToDeviceUnits(Image == null ? 42 : 88);
            return new Size(Math.Min(size.Width, Math.Max(minimum, available)), size.Height);
        }
    }

    internal sealed class BarRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
            using var brush = new SolidBrush(e.ToolStrip.BackColor);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is InfoLabel) e.TextFormat |= TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (e.Item is ToolStripButton { Checked: true, Enabled: true }) e.TextColor = Blue;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBorder(e); return; }
            using var pen = new Pen(Line);
            int y = e.ToolStrip.Dock == DockStyle.Bottom ? 0 : e.ToolStrip.Height - 1;
            e.Graphics.DrawLine(pen, 0, y, e.ToolStrip.Width, y);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            if (!e.Vertical) { base.OnRenderSeparator(e); return; }
            using var pen = new Pen(Line);
            int x = e.Item.Width / 2, pad = e.Item.Height / 5;
            e.Graphics.DrawLine(pen, x, pad, x, e.Item.Height - pad);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) => PaintItem(e);
        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) => PaintItem(e);

        private static void PaintItem(ToolStripItemRenderEventArgs e)
        {
            var item = e.Item;
            Color background;
            if (item is ExecuteButton && item.Enabled)
                background = item.Pressed ? Color.FromArgb(6, 87, 57) : item.Selected ? Color.FromArgb(9, 108, 72) : Green;
            else if (item is ToolStripButton { Checked: true } || item.Pressed) background = Selection;
            else if (item.Selected && item.Enabled) background = Hover;
            else return;
            int radius = item.Owner?.LogicalToDeviceUnits(5) ?? 5;
            var previous = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(background);
            e.Graphics.FillRoundedRectangle(fill, new Rectangle(Point.Empty, item.Size), new Size(radius, radius));
            e.Graphics.SmoothingMode = previous;
        }
    }
}
