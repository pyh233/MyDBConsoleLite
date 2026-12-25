using System.Data;

namespace MyDBConsoleLite;

internal static class PageStyle
{
    internal static readonly Color Ink = Color.FromArgb(36, 48, 66);
    internal static readonly Color Muted = Color.FromArgb(96, 112, 133);
    internal static readonly Color Blue = Color.FromArgb(22, 101, 210);
    internal static readonly Color Green = Color.FromArgb(10, 128, 76);
    internal static readonly Color Red = Color.FromArgb(189, 53, 59);
    internal static readonly Color Line = Color.FromArgb(222, 228, 237);
    internal static readonly Color Light = Color.FromArgb(245, 248, 252);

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

    internal static ToolStrip Bar(params ToolStripItem[] items) => new(items)
    {
        Dock = DockStyle.Top,
        GripStyle = ToolStripGripStyle.Hidden,
        BackColor = Color.White,
        ForeColor = Ink,
        Padding = new Padding(7, 5, 7, 5),
        Renderer = new BarRenderer(),
        TabStop = true
    };

    internal static ToolStripButton Button(string title, string tip, Color color) => new(title)
    {
        ForeColor = color,
        DisplayStyle = ToolStripItemDisplayStyle.Text,
        ToolTipText = tip,
        Padding = new Padding(6, 2, 6, 2),
        Margin = new Padding(1, 1, 1, 2)
    };

    internal static ToolStripComboBox Picker(int width, params string[] options)
    {
        var picker = new ToolStripComboBox
        {
            AutoSize = false,
            Width = width,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.System
        };
        picker.Items.AddRange(options);
        if (options.Length > 0) picker.SelectedIndex = 0;
        return picker;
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
            return new Size(Math.Min(size.Width, Math.Max(42, available)), size.Height);
        }
    }

    private sealed class BarRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is InfoLabel) e.TextFormat |= TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Line);
            int y = e.ToolStrip.Dock == DockStyle.Bottom ? 0 : e.ToolStrip.Height - 1;
            e.Graphics.DrawLine(pen, 0, y, e.ToolStrip.Width, y);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item is not ToolStripButton button) return;
            if (!button.Checked && !button.Selected && !button.Pressed) return;
            using var fill = new SolidBrush(button.Checked ? Blue : Color.FromArgb(228, 239, 255));
            e.Graphics.FillRectangle(fill, new Rectangle(Point.Empty, button.Size));
        }
    }
}

internal static class GridTools
{
    private sealed class ResultGrid : DataGridView
    {
        internal int Offset;
        internal string FindText = "";

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (ReadOnly && DataSource is DataTable && keys is (Keys.Control | Keys.F) or Keys.F3 or (Keys.Shift | Keys.F3))
            {
                FindOnPage(this, keys == (Keys.Control | Keys.F), keys.HasFlag(Keys.Shift));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }
        internal ResultGrid() => DoubleBuffered = true;

        protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
        {
            base.OnRowPostPaint(e);
            if (!RowHeadersVisible) return;
            var box = new Rectangle(e.RowBounds.Left, e.RowBounds.Top, RowHeadersWidth - 2, e.RowBounds.Height);
            TextRenderer.DrawText(e.Graphics, (Offset + (long)e.RowIndex + 1).ToString(), Font, box,
                PageStyle.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex == -1 && e.ColumnIndex >= 0 && e.Graphics is { } graphics &&
                Columns[e.ColumnIndex].Tag is string { Length: > 0 } type)
            {
                e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border);
                var box = e.CellBounds;
                box.Inflate(-LogicalToDeviceUnits(7), -LogicalToDeviceUnits(3));
                box.Height /= 2;
                var column = Columns[e.ColumnIndex];
                var direction = column.HeaderCell.SortGlyphDirection;
                string suffix = direction == SortOrder.None ? "" : direction == SortOrder.Ascending ? "  ↑" : "  ↓";
                const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                                              TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
                TextRenderer.DrawText(graphics, column.HeaderText + suffix, ColumnHeadersDefaultCellStyle.Font,
                    box, PageStyle.Ink, flags);
                box.Y += box.Height;
                TextRenderer.DrawText(graphics, type, Font, box, PageStyle.Blue, flags);
                e.Handled = true;
                return;
            }
            base.OnCellPainting(e);
        }
    }

    // Walk the existing sorted data view in display order. Reading grid.Rows for each
    // nonmatching cell would force WinForms to instantiate every row on a large page.
    internal static void FindOnPage(DataGridView control, bool prompt = true, bool previous = false)
    {
        if (control is not ResultGrid grid || grid.DataSource is not DataTable table) return;
        if (prompt || grid.FindText.Length == 0)
        {
            var term = ConnectionDialog.Prompt(grid, "查找当前页  ·  F3 下一个，Shift+F3 上一个", grid.FindText);
            if (string.IsNullOrEmpty(term) || grid.IsDisposed || grid.DataSource != table) return;
            grid.FindText = term;
        }
        var columns = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible)
            .OrderBy(c => c.DisplayIndex).ToArray();
        var rows = table.DefaultView;
        int width = columns.Length;
        if (width == 0) return;
        var current = grid.CurrentCell;
        int cursor = prompt || current == null || !current.Selected ? -1 :
            current.RowIndex * width + Array.IndexOf(columns, current.OwningColumn);
        int length = rows.Count * width;
        for (int i = 0; i < length; i++)
        {
            cursor += previous ? -1 : 1;
            if (cursor < 0) cursor = length - 1;
            if (cursor == length) cursor = 0;
            int row = cursor / width;
            var column = columns[cursor % width];
            object cell = rows[row][column.DataPropertyName];
            if (!(cell is DBNull ? "NULL" : cell.ToString() ?? "").Contains(grid.FindText, StringComparison.OrdinalIgnoreCase))
                continue;
            grid.ClearSelection();
            grid.CurrentCell = grid[column.Index, row];
            grid.CurrentCell.Selected = true;
            grid.Focus();
            return;
        }
        MessageBox.Show(grid, "当前页未找到匹配的单元格。", "查找");
    }

    public static DataGridView Create()
    {
        var grid = new ResultGrid
        {
            Dock = DockStyle.Fill,
            BindingContext = new BindingContext(),
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToOrderColumns = true,
            SelectionMode = DataGridViewSelectionMode.RowHeaderSelect,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
            BorderStyle = BorderStyle.None,
            BackgroundColor = Color.White,
            GridColor = PageStyle.Line,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            RowHeadersWidthSizeMode = DataGridViewRowHeadersWidthSizeMode.DisableResizing
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            ForeColor = PageStyle.Ink, BackColor = Color.White,
            SelectionBackColor = Color.FromArgb(218, 234, 255), SelectionForeColor = PageStyle.Ink,
            Padding = new Padding(5, 0, 5, 0), NullValue = "NULL"
        };
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 252, 254);
        var bold = new Font(grid.Font, FontStyle.Bold);
        grid.Disposed += (_, _) => bold.Dispose();
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            Font = bold, BackColor = PageStyle.Light, ForeColor = PageStyle.Ink,
            SelectionBackColor = PageStyle.Light, SelectionForeColor = PageStyle.Blue,
            Padding = new Padding(5, 0, 5, 0), WrapMode = DataGridViewTriState.False
        };
        grid.RowHeadersDefaultCellStyle.BackColor = PageStyle.Light;
        grid.RowHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(224, 237, 255);
        grid.RowHeadersDefaultCellStyle.ForeColor = Color.Transparent;
        grid.RowHeadersDefaultCellStyle.SelectionForeColor = Color.Transparent;
        grid.TopLeftHeaderCell.Value = "#";
        grid.CellFormatting += (_, e) =>
        {
            if (e.Value is null or DBNull && e.CellStyle is { } style) style.ForeColor = PageStyle.Muted;
        };
        return grid;
    }

    public static void Bind(DataGridView grid, DataTable data) => Bind(grid, data, null, 0);

    internal static void Bind(DataGridView grid, DataTable data, DataTable? fields, int offset)
    {
        var metadata = new Dictionary<string, (string Type, string Comment)>(StringComparer.Ordinal);
        if (fields != null && fields.Columns.Count >= 3)
            foreach (DataRow row in fields.Rows)
                metadata[$"{row[0]}"] = ($"{row[1]}", $"{row[2]}");

        grid.SuspendLayout();
        try
        {
            grid.DataSource = null;
            grid.Columns.Clear();
            if (grid is ResultGrid result) result.Offset = offset;
            grid.RowTemplate.Height = Math.Max(grid.Font.Height + 8, grid.LogicalToDeviceUnits(27));
            grid.RowHeadersWidth = Math.Max(grid.LogicalToDeviceUnits(44),
                TextRenderer.MeasureText($"{offset + (long)data.Rows.Count}", grid.Font).Width + 12);
            grid.DataSource = data;
            bool detailed = false;
            foreach (DataGridViewColumn column in grid.Columns)
            {
                var field = data.Columns[column.DataPropertyName];
                if (field is null) continue;
                string type = field.ExtendedProperties["Type"] as string ?? "";
                string comment = "";
                if (metadata.TryGetValue(field.ColumnName, out var info))
                {
                    if (info.Type.Length > 0) type = info.Type;
                    comment = info.Comment;
                }
                column.HeaderText = field.Caption;
                column.HeaderCell.ToolTipText = string.Join(Environment.NewLine,
                    new[] { field.Caption, type, comment }.Where(s => !string.IsNullOrWhiteSpace(s)));
                column.Tag = type;
                detailed |= type.Length > 0;
                if (IsNumber(type)) column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

                int width = Math.Max(TextRenderer.MeasureText(field.Caption, grid.ColumnHeadersDefaultCellStyle.Font).Width,
                    TextRenderer.MeasureText(type, grid.Font).Width) + grid.LogicalToDeviceUnits(30);
                for (int i = 0; i < Math.Min(24, data.Rows.Count); i++)
                {
                    string sample = $"{data.Rows[i][field]}";
                    if (sample.Length > 60) sample = sample[..60];
                    width = Math.Max(width, TextRenderer.MeasureText(sample, grid.Font).Width + grid.LogicalToDeviceUnits(17));
                }
                column.Width = Math.Clamp(width, grid.LogicalToDeviceUnits(80), grid.LogicalToDeviceUnits(340));
            }
            grid.ColumnHeadersHeight = detailed
                ? Math.Max(grid.LogicalToDeviceUnits(45), grid.Font.Height * 2 + 8)
                : Math.Max(grid.LogicalToDeviceUnits(31), grid.Font.Height + 8);
            grid.ClearSelection();
        }
        finally { grid.ResumeLayout(); }
    }

    private static bool IsNumber(string type) =>
        type.Split('(', ' ', '[')[0].ToUpperInvariant() is
            "INT" or "INT2" or "INT4" or "INT8" or "INT16" or "INT32" or "INT64" or "INTEGER" or
            "BIGINT" or "TINYINT" or "SMALLINT" or "MEDIUMINT" or "FLOAT" or "FLOAT4" or "FLOAT8" or
            "DECIMAL" or "REAL" or "MONEY" or "NUMERIC" or "DOUBLE" or "NUMBER" or "SERIAL" or "BIGSERIAL";

    public static void Export(DataGridView grid, DbKind kind, DbObject? table = null, DataTable? fields = null)
    {
        if (grid.IsDisposed || grid.DataSource is not DataTable data || data.Columns.Count == 0) return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出当前表格", FileName = "查询结果",
            Filter = "CSV 表格（防止公式执行）|*.csv|JSON 文件|*.json|" +
                (kind == DbKind.SqlServer ? "" : "SQL 插入语句|*.sql|") + "CSV 数据交换（原始值）|*.csv",
            AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(grid) != DialogResult.OK || grid.IsDisposed) return;
        int format = kind == DbKind.SqlServer && dialog.FilterIndex == 3 ? 4 : dialog.FilterIndex;
        if (format == 4 && MessageBox.Show(grid,
            "原始 CSV 保留全部文本，表格软件可能将部分内容当作公式执行。仅用于数据库交换，继续导出吗？",
            "导出原始 CSV", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        string file = dialog.FileName;
        using var source = new CancellationTokenSource();
        using var progress = new Form
        {
            Text = "正在导出", ClientSize = new Size(390, 96), FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
            ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
            StartPosition = FormStartPosition.CenterParent
        };
        var label = new Label
        {
            Text = Path.GetFileName(file), UseMnemonic = false, AutoEllipsis = true,
            Location = new Point(18, 16), Size = new Size(352, 24)
        };
        var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(18, 52), Size = new Size(252, 20) };
        var cancel = new Button { Text = "取消", Location = new Point(285, 47), Size = new Size(86, 30) };
        progress.Controls.AddRange([label, bar, cancel]);
        Exception? failure = null;
        bool finished = false;
        cancel.Click += (_, _) => progress.Close();
        progress.CancelButton = cancel;
        progress.FormClosing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            source.Cancel();
            cancel.Enabled = false;
            label.Text = "正在取消…";
        };
        // Keep the source view stable during export, including its current sort order.
        progress.Shown += async (_, _) =>
        {
            try
            {
                await Task.Run(() => ExportFile(file, format, data, kind, table, fields, source.Token));
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception error) { failure = error; }
            finally
            {
                finished = true;
                progress.Close();
            }
        };
        progress.ShowDialog(grid);
        if (failure != null) MessageBox.Show(grid, failure.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private static void ExportFile(string file, int format, DataTable data, DbKind kind,
        DbObject? table, DataTable? fields, CancellationToken ct)
    {
        bool replace = File.Exists(file);
        string temporary = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                switch (format)
                {
                    case 2: Transfer.WriteJson(stream, data, ct); break;
                    case 3: Transfer.WriteSql(stream, data, kind, table, fields, ct); break;
                    default: Transfer.WriteCsv(stream, data, format == 1, ct); break;
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, file, replace);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}
