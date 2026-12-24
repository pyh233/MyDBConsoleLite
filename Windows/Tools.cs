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
