using System.Diagnostics;

namespace MyDBConsoleLite;

internal sealed partial class MainForm
{
    private bool checking;

    private async Task CheckUpdatesAsync()
    {
        if (checking) return;
        checking = true;
        try
        {
            var (available, result) = await Updates.CheckAsync(closing.Token);
            if (closing.IsCancellationRequested) return;
            if (!available)
                MessageBox.Show(this, result, "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (MessageBox.Show(this, result + "\n是否在浏览器中打开 GitHub 下载页？",
                         "检查更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(Updates.LatestUrl) { UseShellExecute = true });
        }
        catch (OperationCanceledException) when (!closing.IsCancellationRequested)
        {
            Warn("检查更新超时，请稍后重试。");
        }
        finally { checking = false; }
    }

    private async Task DesignSelectedAsync()
    {
        if (current?.Object is not { IsView: false } table) { Warn("请先选择一张表。"); return; }
        await DesignAsync(table);
    }

    private async Task DesignAsync(DbObject? table)
    {
        if (!SelectDatabase(out var db, out string schema)) return;
        if (db.Profile.ReadOnly) { Warn("此连接为只读模式。"); return; }
        var design = await db.DesignerAsync(schema, table, closing.Token);
        if (closing.IsCancellationRequested || sessions.GetValueOrDefault(db.Profile.Id) != db) return;
        using var dialog = new TableDesigner(design, db.Profile.Kind, schema, table == null);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            AddQuery(db, schema, dialog.Sql, "设计 · " + design.Name).Dirty = true;
    }

    private async Task CreateIndexAsync(DbSession db, DbObject table)
    {
        if (table.IsView || db.Profile.ReadOnly) return;
        var fields = await db.FieldsAsync(table, closing.Token);
        if (closing.IsCancellationRequested || sessions.GetValueOrDefault(db.Profile.Id) != db) return;
        using var dialog = new Form
        {
            Text = "创建索引  ·  " + table.Name, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(470, 352), MinimumSize = new Size(415, 300), ShowInTaskbar = false,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi
        };
        var columns = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
        foreach (var field in fields) columns.Items.Add(field.Name);
        var name = new ToolStripTextBox { AutoSize = false, Width = 210 };
        name.TextBox.PlaceholderText = "留空时根据第一个字段生成";
        var unique = PageStyle.Button("唯一索引", "要求索引键值唯一", PageStyle.Blue);
        unique.CheckOnClick = true;
        unique.CheckedChanged += (_, _) => unique.ForeColor = unique.Checked ? Color.White : PageStyle.Blue;
        var preview = PageStyle.Button("生成 SQL →", "在查询页查看并手动运行", PageStyle.Green);
        preview.Alignment = ToolStripItemAlignment.Right;
        preview.Click += (_, _) =>
        {
            if (columns.CheckedItems.Count == 0) { MessageBox.Show(dialog, "请选择至少一个字段。"); return; }
            dialog.DialogResult = DialogResult.OK;
        };
        var footer = PageStyle.Bar(preview, new PageStyle.InfoLabel { Text = "按列表顺序创建，可在 SQL 中调整字段顺序。" });
        footer.Dock = DockStyle.Bottom;
        dialog.Controls.AddRange([columns, footer, PageStyle.Bar(new ToolStripLabel("索引名"), name, unique)]);
        if (dialog.ShowDialog(this) != DialogResult.OK || sessions.GetValueOrDefault(db.Profile.Id) != db) return;
        string Id(string value) => Transfer.Identifier(db.Profile.Kind, value);
        var selected = columns.CheckedItems.Cast<string>().ToArray();
        string index = name.Text.Trim();
        if (index.Length == 0) index = $"idx_{table.Name}_{selected[0]}";
        string target = db.Profile.Kind == DbKind.SQLite ? Id(table.Name) : db.Qualified(table);
        string qualifier = unique.Checked ? "UNIQUE " : "";
        string sql = $"CREATE {qualifier}INDEX {Id(index)} ON {target} ({string.Join(", ", selected.Select(Id))});";
        AddQuery(db, table.Schema, sql, "创建索引 · " + table.Name).Dirty = true;
    }

    private void ShowHistory()
    {
        if (current == null || !sessions.TryGetValue(current.Id, out var db))
        { Warn("请选择已打开的连接。"); return; }
        var entries = db.History;
        if (entries.Count == 0)
        {
            MessageBox.Show(this, "当前连接还没有成功运行的查询。断开连接后历史记录会自动清空。", "查询历史");
            return;
        }
        using var dialog = new Form
        {
            Text = "查询历史  ·  " + db.Profile.Name, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(770, 500), ShowInTaskbar = false, MinimumSize = new Size(450, 300),
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi
        };
        var grid = GridTools.Create();
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AutoGenerateColumns = false;
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Time", HeaderText = "时间", Width = 164 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Schema", HeaderText = "数据库", Width = 115 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Sql", HeaderText = "SQL",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        var code = new CodeEditor { ReadOnly = true, Dock = DockStyle.Fill, Dialect = db.Profile.Kind };
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = dialog.ClientSize, SplitterDistance = 230, BackColor = PageStyle.Line };
        split.Panel1.Controls.Add(grid);
        split.Panel2.Controls.Add(code);
        var open = PageStyle.Button("打开查询", "在新标签页中打开，不运行 SQL", PageStyle.Blue);
        var bar = PageStyle.Bar(open, new ToolStripLabel("仅保留本次连接中最近的成功查询，最多 100 条、合计 52 万字符，断开后清空。"));
        open.Click += (_, _) => dialog.DialogResult = DialogResult.OK;
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) dialog.DialogResult = DialogResult.OK; };
        grid.CurrentCellChanged += (_, _) => code.Text = (grid.CurrentRow?.DataBoundItem as HistoryItem)?.Sql ?? "";
        dialog.Controls.AddRange([split, bar]);
        grid.DataSource = entries;
        if (dialog.ShowDialog(this) == DialogResult.OK && grid.CurrentRow?.DataBoundItem is HistoryItem item)
            AddQuery(db, item.Schema, item.Sql);
    }
}
