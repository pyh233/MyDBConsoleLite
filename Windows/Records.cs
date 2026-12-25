using System.Data;

namespace MyDBConsoleLite;

internal sealed partial class TablePage
{
    private readonly ToolStripTextBox filter = new() { AutoSize = false, Width = 208, ToolTipText = "输入 WHERE 条件后按回车" };
    private readonly ToolStripButton apply = PageStyle.Button("筛选", "应用 WHERE 条件", PageStyle.Blue, Glyph.Filter);
    private readonly ToolStripButton clear = PageStyle.Button("清除", "移除筛选", PageStyle.Muted);
    private readonly ToolStripButton insert = PageStyle.Button("新增", "添加一条记录", PageStyle.Green, Glyph.Add);
    private readonly ToolStripButton edit = PageStyle.Button("编辑", "按主键编辑当前记录", PageStyle.Blue, Glyph.Edit);
    private readonly ToolStripButton duplicate = PageStyle.Button("复制行", "基于当前行新增记录", PageStyle.Blue, Glyph.Copy);
    private readonly ToolStripButton delete = PageStyle.Button("删除", "按主键删除当前记录", PageStyle.Red, Glyph.Delete);
    private readonly ToolStripButton import = PageStyle.Button("导入", "从 UTF-8 CSV 导入记录", PageStyle.Blue, Glyph.Import);
    private string condition = "";
    internal bool IsWriting { get; private set; }
    private DataRow? SelectedRow => (grid.CurrentRow?.DataBoundItem as DataRowView)?.Row;

    private ToolStrip RecordTools()
    {
        filter.TextBox.PlaceholderText = "WHERE 条件，回车筛选";
        filter.TextBox.MaxLength = 8192;
        grid.CellMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.ColumnIndex < 0 || e.RowIndex < 0 || tab != Tab.Data ||
                loading != null || IsExporting) return;
            grid.CurrentCell = grid[e.ColumnIndex, e.RowIndex];
            ShowFilterMenu(grid.PointToClient(Cursor.Position));
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyData is not (Keys.Apps or (Keys.Shift | Keys.F10)) || grid.CurrentCell is not { } cell ||
                tab != Tab.Data || loading != null || IsExporting) return;
            e.SuppressKeyPress = true;
            var bounds = grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
            ShowFilterMenu(new Point(bounds.Left, bounds.Bottom));
        };
        var tools = PageStyle.Bar(filter, apply, clear);
        if (!obj.IsView && !session.Profile.ReadOnly && session.Profile.Kind != DbKind.SqlServer)
            tools.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), insert, edit, duplicate, delete, import });
        filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            apply.PerformClick();
        };
        apply.Click += async (_, _) =>
        {
            condition = filter.Text;
            await LoadPageAsync(0);
        };
        clear.Click += (_, _) => { filter.Text = ""; apply.PerformClick(); };
        grid.CurrentCellChanged += (_, _) => UpdateRecordButtons();
        grid.SelectionChanged += (_, _) => UpdateRecordButtons();
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && edit.Enabled && edit.Available) edit.PerformClick();
        };
        foreach (var button in new[] { insert, edit, duplicate, delete, import })
            button.Click += async (_, _) => await WriteAsync(button);
        return tools;
    }

    private void ShowFilterMenu(Point location)
    {
        if (SelectedRow is not { } row || grid.CurrentCell?.OwningColumn is not { } column ||
            row.Table.Columns[column.DataPropertyName] is not { } field) return;
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) => menu.Dispose();
        menu.Items.Add("追加匹配条件", null, (_, _) => Append(false));
        menu.Items.Add("追加排除条件", null, (_, _) => Append(true));
        menu.Show(grid, location);

        void Append(bool exclude)
        {
            if (IsDisposed || tab != Tab.Data || loading != null || IsExporting ||
                grid.DataSource != row.Table || !apply.Enabled) return;
            try
            {
                filter.Text = CellFilter.Append(session.Profile.Kind, row, field.Ordinal, exclude, filter.Text, fields);
                filter.TextBox.Select(filter.Text.Length, 0);
                filter.Focus();
                SetStatus("已追加条件，按回车应用。");
            }
            catch (ArgumentException error) { SetStatus(error.Message, true); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                SetStatus("筛选条件过于复杂，请改用 SQL 查询。", true);
            }
        }
    }

    private void UpdateRecordButtons()
    {
        if (filter.Owner != null) filter.Owner.Visible = tab == Tab.Data;
        filter.Enabled = apply.Enabled = clear.Enabled = tab == Tab.Data && loading == null;
        insert.Enabled = import.Enabled = !obj.IsView && !session.Profile.ReadOnly && session.Profile.Kind != DbKind.SqlServer && tab == Tab.Data && CurrentGrid != null;
        duplicate.Enabled = insert.Enabled && grid.SelectedRows.Count <= 1 &&
            grid.GetCellCount(DataGridViewElementStates.Selected) > 0 && SelectedRow is { } row && !DbSession.RowOmitted(row);
        edit.Enabled = delete.Enabled = duplicate.Enabled && fields?.AsEnumerable().Any(row => row[3] is "PRI" or "是") == true;
    }

    private async Task WriteAsync(ToolStripButton action)
    {
        if (loading != null || IsExporting || !action.Enabled || session.Profile.ReadOnly || session.Profile.Kind == DbKind.SqlServer || obj.IsView || tab != Tab.Data) return;
        var selected = action == insert || action == import ? null : SelectedRow;
        if (selected == null && action != insert && action != import) return;
        using var source = new CancellationTokenSource();
        loading = source;
        IsWriting = true;
        UpdateButtons();
        var token = source.Token;
        string target = $"{PageStyle.Label(session.Profile)}  /  {obj.Schema}  /  {obj.Name}";
        bool Confirm(string text) => MessageBox.Show(this, target + "\n\n" + text,
            "确认" + action.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        string? result = null;
        try
        {
            if (action == import)
            {
                using var dialog = new OpenFileDialog { Title = "导入 CSV", Filter = "UTF-8 CSV 文件|*.csv" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!Confirm($"将 {Path.GetFileName(dialog.FileName)} 中的数据追加到此表？\n\n" +
                    "首行须为字段名。未加引号的 \\N 代表 NULL，空字段保留为空字符串。\n最多 8 MB、10,000 行。任一行失败则回滚。")) return;
                SetStatus("正在导入…");
                using var file = File.OpenRead(dialog.FileName);
                int count = await session.ImportAsync(obj, file, token);
                result = $"已导入 {count:N0} 条记录";
            }
            else
            {
                var columns = await session.FieldsAsync(obj, token);
                token.ThrowIfCancellationRequested();
                if (action == edit || action == delete)
                {
                    if (columns.All(f => !f.Primary)) throw new InvalidOperationException("此表没有主键，无法安全定位记录。");
                }
                Dictionary<string, string?>? values = null;
                if (action == delete)
                {
                    string key = string.Join("，", columns.Where(f => f.Primary).Select(f => $"{f.Name} = {selected![f.Name]}"));
                    if (!Confirm($"确定删除这条记录吗？\n{key}")) return;
                }
                else
                {
                    if (action == duplicate && selected != null)
                    {
                        int index = selected.Table.Rows.IndexOf(selected);
                        if (columns.Any(f => !f.Primary && !f.Auto && !f.Generated &&
                            selected.Table.Columns[f.Name] is { } column && !selected.IsNull(column) && DbSession.BinaryCell(column, index)))
                            throw new InvalidOperationException("该记录包含二进制数据，请在 SQL 编辑器中复制。");
                    }
                    using var dialog = new RecordDialog(action.Text + "  ·  " + target, columns, selected, action == edit);
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    values = dialog.Values;
                }
                token.ThrowIfCancellationRequested();
                SetStatus("正在写入…");
                await session.ChangeAsync(obj, action == duplicate ? null : selected, values, token);
                result = action == delete ? "已删除记录" : action == edit ? "已更新记录" : "已新增记录";
            }
        }
        catch (OperationCanceledException) { if (!IsDisposed) SetStatus("已请求停止，请刷新确认写入结果。"); }
        catch (Exception error)
        {
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this, error.Message, "未能完成操作", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            loading = null;
            IsWriting = false;
            if (!IsDisposed && !Disposing) UpdateButtons();
        }
        if (result == null || IsDisposed || Disposing) return;
        if (action == delete && selected!.Table.Rows.Count == 1) offset = Math.Max(0, offset - PageSize);
        await ReloadAsync();
        if (!IsDisposed && !Disposing) SetStatus(result + "  ·  " + status.Text);
    }
}

internal sealed class RecordDialog : Form
{
    private readonly DataGridView grid = GridTools.Create();
    public Dictionary<string, string?> Values { get; } = [];

    public RecordDialog(string title, List<DesignField> fields, DataRow? source, bool updating)
    {
        Text = title;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(620, 310);
        ClientSize = new Size(790, 475);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        string initial = updating ? "保持" : "默认";
        grid.ReadOnly = false;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 32;
        grid.ColumnHeadersHeight = 32;
        grid.DefaultCellStyle.NullValue = "";
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.Columns.Add("Name", "字段");
        grid.Columns["Name"]!.Width = 170;
        grid.Columns.Add("Type", "类型");
        grid.Columns["Type"]!.Width = 140;
        grid.Columns["Name"]!.ReadOnly = grid.Columns["Type"]!.ReadOnly = true;
        grid.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "写入方式", Name = "Mode", Width = 105,
            DataSource = new[] { initial, "指定值", "NULL" }, FlatStyle = FlatStyle.Flat });
        grid.Columns.Add("Value", "值");
        grid.Columns["Value"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        int sourceIndex = source == null ? -1 : source.Table.Rows.IndexOf(source);
        foreach (var field in fields)
        {
            bool hasValue = source != null && source.Table.Columns.Contains(field.Name);
            bool binary = hasValue && DbSession.BinaryCell(source!.Table.Columns[field.Name]!, sourceIndex);
            bool locked = field.Generated || field.Auto || updating && field.Primary || binary;
            bool copy = !updating && hasValue && !locked && !field.Primary;
            var value = hasValue && (updating || copy) ? source![field.Name] as string : null;
            string mode = copy ? value == null ? "NULL" : "指定值" : initial;
            var row = grid.Rows[grid.Rows.Add(field.Name, field.Type, mode, value ?? "")];
            row.Tag = field;
            row.Cells["Name"].ToolTipText = field.Comment;
            if (!locked) continue;
            row.ReadOnly = true;
            row.DefaultCellStyle.ForeColor = PageStyle.Muted;
        }
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == grid.Columns["Value"]!.Index)
                grid.Rows[e.RowIndex].Cells["Mode"].Value = "指定值";
        };
        var save = PageStyle.Button(updating ? "确认更新" : "确认新增", "写入当前表", PageStyle.Blue);
        save.Alignment = ToolStripItemAlignment.Right;
        save.Click += (_, _) =>
        {
            if (!grid.EndEdit()) return;
            Values.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var field = (DesignField)row.Tag!;
                string? mode = row.Cells["Mode"].Value as string;
                if (row.ReadOnly || mode == initial) continue;
                if (mode == "NULL" && !field.Nullable)
                {
                    MessageBox.Show(this, $"字段「{field.Name}」不允许 NULL。");
                    return;
                }
                Values[field.Name] = mode == "NULL" ? null : $"{row.Cells["Value"].Value}";
            }
            if (Values.Count == 0) { MessageBox.Show(this, "请至少指定一个字段。"); return; }
            DialogResult = DialogResult.OK;
        };
        var cancel = PageStyle.Button("取消", "关闭", PageStyle.Muted);
        cancel.Alignment = ToolStripItemAlignment.Right;
        cancel.Click += (_, _) => Close();
        var bar = PageStyle.Bar(save, cancel, new PageStyle.InfoLabel { Text = updating
            ? "编辑值时会自动改为指定值。主键、自增列和生成列只读。"
            : "选择默认会省略该列。指定值留空代表空字符串。" });
        bar.Dock = DockStyle.Bottom;
        Controls.AddRange([grid, bar]);
    }
}
