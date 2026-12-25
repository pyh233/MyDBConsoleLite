using System.ComponentModel;
using System.Diagnostics;

namespace MyDBConsoleLite;

internal sealed class QueryPage : UserControl
{
    private static readonly int[] Limits = [500, 1000, 5000, 10000];
    private readonly DbSession session;
    private readonly string schema;
    private readonly CodeEditor editor = new() { Dock = DockStyle.Fill, AccessibleName = "SQL 编辑器" };
    private readonly ToolStripButton run = PageStyle.Button("运行", "运行选中 SQL 或全文  Ctrl+Enter", PageStyle.Green, Glyph.Run);
    private readonly ToolStripButton stop = PageStyle.Button("停止", "取消当前查询  Esc", PageStyle.Red, Glyph.Stop);
    private readonly ToolStripButton find = PageStyle.Button("查找", "查找当前页，不重新执行 SQL  Ctrl+F", PageStyle.Blue, Glyph.Search);
    private readonly ToolStripButton export = PageStyle.Button("导出", "导出当前结果集为 CSV、JSON 或 SQL", PageStyle.Blue, Glyph.Export);
    private readonly ToolStripComboBox limit = PageStyle.Picker(100, Limits.Select(n => $"{n:N0} 行").ToArray());
    private readonly ToolStripComboBox selector = PageStyle.Picker(110);
    private readonly ToolStripLabel resultLabel = new("查询结果", Icons.Get(Glyph.Table)) { ForeColor = PageStyle.Ink };
    private readonly PageStyle.InfoLabel status = new() { ForeColor = PageStyle.Muted };
    private readonly ToolStripLabel position = new() { ForeColor = PageStyle.Muted, Alignment = ToolStripItemAlignment.Right };
    private readonly DataGridView grid = GridTools.Create();
    private readonly TextBox message = new()
    {
        ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Color.White
    };
    private readonly Panel note = new() { Dock = DockStyle.Fill, Padding = new Padding(14), BackColor = Color.White };
    private List<DbResult> results = [];
    private CancellationTokenSource? current;
    private string duration = "";
    private bool dirty;

    internal bool IsRunning => current != null;
    public event Action? DirtyChanged;
    internal long ResultBytes => results.Sum(result => ResultMemory.Estimate(result.Data));
    internal bool IsExporting { get; private set; }
    internal event Action? ResultsLoaded;
    internal event Action? TargetActivated;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Sql { get => editor.Text; set => editor.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Dirty
    {
        get => dirty;
        set
        {
            if (dirty == value) return;
            dirty = value;
            DirtyChanged?.Invoke();
        }
    }

    public DataGridView? CurrentGrid => grid.ColumnCount > 0 ? grid : null;

    public QueryPage(DbSession session, string schema, string sql)
    {
        this.session = session;
        this.schema = schema;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        editor.Dialect = session.Profile.Kind;
        editor.Text = sql;
        editor.TextChanged += (_, _) => Dirty = true;
        editor.SelectionChanged += (_, _) => ShowPosition();
        editor.KeyDown += async (_, e) =>
        {
            if (editor.IsComposing || e.KeyData != (Keys.Control | Keys.Enter)) return;
            e.SuppressKeyPress = true;
            await RunAsync();
        };
        editor.Enter += (_, _) =>
        {
            TargetActivated?.Invoke();
            ShowPosition();
        };
        bool server = session.Profile.Kind == DbKind.SqlServer;
        string context = PageStyle.Label(session.Profile) + (server ? $"  /  {SqlServer.Database(session.Profile)}" : "") +
            (schema.Length == 0 ? "" : $"  /  {schema}");
        if (session.Profile.ReadOnly) context += "  ·  只读";
        var connection = new PageStyle.InfoLabel
        {
            Image = Icons.Get(Glyph.Database), Text = context, AutoToolTip = false,
            ToolTipText = context + "。同一连接的查询选项卡共享事务。",
            ForeColor = PageStyle.Tint(session.Profile, PageStyle.Muted)
        };
        // Opening the inspector must not hide the target behind the overflow menu.
        run.Overflow = stop.Overflow = connection.Overflow = ToolStripItemOverflow.Never;
        limit.SelectedIndex = 1;
        limit.Alignment = ToolStripItemAlignment.Right;
        limit.ToolTipText = "每个结果集最多显示的记录数";
        selector.ToolTipText = "切换查询结果集";
        selector.SelectedIndexChanged += (_, _) => DisplayResult();
        run.Click += async (_, _) => await RunAsync();
        stop.Click += (_, _) => Stop();
        stop.Enabled = false;
        export.Click += (_, _) =>
        {
            if (IsExporting || current != null) return;
            IsExporting = true;
            try { GridTools.Export(grid, session.Profile.Kind); }
            finally { IsExporting = false; }
        };
        export.Alignment = ToolStripItemAlignment.Right;

        var explain = PageStyle.Button("解释", "查看查询执行计划，不执行分析", PageStyle.Blue, Glyph.Explain);
        explain.Click += async (_, _) => await RunAsync(true);
        var format = PageStyle.Button("格式化", "排版选中的 SQL 或全文", PageStyle.Blue, Glyph.Format);
        format.Click += (_, _) =>
        {
            if (editor.IsComposing) return;
            try
            {
                bool selected = editor.SelectionLength > 0;
                int start = editor.SelectionStart;
                string formatted = SqlTools.Format(selected ? editor.SelectedText : editor.Text);
                if (!selected) editor.SelectAll();
                editor.SelectedText = formatted;
                if (selected) editor.Select(start, formatted.Length);
                editor.Focus();
            }
            catch (Exception e) { SetStatus(e.Message, PageStyle.Red); }
        };
        if (server)
        {
            explain.Available = format.Available = false;
            export.ToolTipText = "导出当前结果集为 CSV 或 JSON";
            connection.ToolTipText += "架构仅用于浏览和生成 SQL，未限定架构时遵循登录账号的默认架构。";
        }
        var bar = PageStyle.Bar(run, stop, explain, format, new ToolStripSeparator(), limit, connection);
        find.Click += (_, _) => GridTools.FindOnPage(grid);
        find.Alignment = ToolStripItemAlignment.Right;
        var resultsBar = PageStyle.Bar(resultLabel, selector, export, find, status);
        resultsBar.BackColor = PageStyle.Light;
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(680, 500),
            SplitterDistance = 200, SplitterWidth = 4, BackColor = PageStyle.Line,
            TabStop = false
        };
        split.Panel1.BackColor = Color.White;
        split.Panel1.Padding = new Padding(0, 12, 5, 5);
        split.Panel1.Controls.AddRange([editor, editor.CreateGutter()]);
        split.Panel2.BackColor = Color.White;
        note.Controls.Add(message);
        split.Panel2.Controls.AddRange([grid, note, resultsBar]);
        Controls.AddRange([split, bar]);
        bar.Items.Add(position);
        ShowPosition();
        ShowMessage("按 Ctrl+Enter 运行选中的 SQL。未选中内容时运行全文。" +
            (server ? "\r\nSQL Server 使用登录账号的默认架构，请写明 [架构].[表名]。每次运行发送一个完整批次，不支持 GO。" : ""), "就绪");
        ActiveControl = editor;
    }

    private void ShowPosition()
    {
        int caret = editor.SelectionStart;
        int line = editor.GetLineFromCharIndex(caret);
        int column = caret - Math.Max(0, editor.GetFirstCharIndexFromLine(line)) + 1;
        position.Text = $"行 {line + 1}，列 {column}";
        run.Text = editor.SelectionLength > 0 ? "运行选中" : "运行";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (editor.IsComposing) return base.ProcessCmdKey(ref msg, keyData);
        if (keyData == (Keys.Control | Keys.F) && CurrentGrid != null)
        {
            GridTools.FindOnPage(grid);
            return true;
        }
        if (keyData == (Keys.Control | Keys.Enter))
        {
            _ = RunAsync();
            return true;
        }
        if (keyData == Keys.Escape && current != null)
        {
            Stop();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public async Task RunAsync(bool explain = false)
    {
        if (current != null || IsExporting || Disposing || IsDisposed) return;
        TargetActivated?.Invoke();
        string sql = editor.SelectionLength > 0 ? editor.SelectedText : Sql;
        if (explain)
        {
            try { sql = SqlTools.Explain(session.Profile.Kind, sql); }
            catch (Exception e) { ShowMessage(e.Message, "无法生成执行计划", true); return; }
        }
        var check = CodeEditor.Inspect(sql, session.Profile.Kind);
        if (!check.HasStatement)
        {
            ShowMessage("请输入或选中 SQL 后再运行。", "没有可运行的 SQL");
            return;
        }
        if (check.NeedsConfirmation)
        {
            if (session.Profile.ReadOnly)
            {
                ShowMessage("此连接为只读模式。请选中可识别的查询语句后再运行。", "只读连接，已取消执行", true);
                return;
            }
            string preview = sql.Length <= 500 ? sql : sql[..500] + "…";
            string target = session.Profile.Kind == DbKind.SqlServer
                ? $"{SqlServer.Database(session.Profile)}（请在 SQL 中明确架构）" : schema;
            string prompt = $"连接  {PageStyle.Label(session.Profile)}  /  {target}\n\n" +
                "同一连接的查询选项卡共享事务。提交或回滚会影响其他选项卡的未提交修改。\n" +
                $"以下 SQL 可能更改数据、结构或连接设置。确认运行吗？\n\n{preview}";
            if (MessageBox.Show(this, prompt, "确认执行 SQL", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes || IsDisposed) return;
        }

        using var source = new CancellationTokenSource();
        current = source;
        run.Enabled = limit.Enabled = false;
        stop.Enabled = true;
        ShowMessage("查询正在运行。按 Esc 可请求停止。", "正在运行…");
        var timer = Stopwatch.StartNew();
        try
        {
            int max = Limits[limit.SelectedIndex];
            var completed = await session.QueryAsync(schema, sql, max, source.Token);
            if (IsDisposed || Disposing) return;
            duration = $"{timer.Elapsed.TotalSeconds:0.000} 秒";
            if (completed.Count == 0)
            {
                ShowMessage("执行成功", duration);
                return;
            }
            results = completed;
            ResultsLoaded?.Invoke();
            if (IsDisposed || Disposing) return;
            for (int i = 0; i < results.Count; i++) selector.Items.Add($"结果 {i + 1} / {results.Count}");
            selector.Visible = results.Count > 1;
            resultLabel.Visible = results.Count == 1;
            selector.SelectedIndex = 0;
        }
        catch (Exception error)
        {
            if (IsDisposed || Disposing) return;
            if (source.IsCancellationRequested || error is OperationCanceledException)
                ShowMessage("查询已停止。已执行的修改可能仍然有效。", "已停止");
            else
                ShowMessage(error.Message, $"执行失败  ·  {timer.Elapsed.TotalSeconds:0.000} 秒", true);
        }
        finally
        {
            current = null;
            if (!IsDisposed && !Disposing)
            {
                run.Enabled = limit.Enabled = true;
                stop.Enabled = false;
            }
        }
    }

    public void Stop()
    {
        if (current is null || current.IsCancellationRequested) return;
        stop.Enabled = false;
        SetStatus("正在停止…", PageStyle.Muted);
        _ = current.CancelAsync();
    }

    private void DisplayResult()
    {
        int i = selector.SelectedIndex;
        if (i < 0 || i >= results.Count || IsDisposed || Disposing) return;
        var result = results[i];
        try
        {
            bool table = result.Data.Columns.Count > 0;
            GridTools.Bind(grid, result.Data);
            grid.Visible = find.Enabled = export.Enabled = table;
            note.Visible = !table;
            message.Text = result.Message;
            message.ForeColor = PageStyle.Ink;
            SetStatus($"{result.Message}  ·  {duration}", result.Truncated ? Color.DarkOrange : PageStyle.Green);
        }
        catch (Exception error)
        {
            ShowMessage(error.Message, "无法显示查询结果", true);
        }
    }

    private void ShowMessage(string text, string summary, bool error = false)
    {
        results = [];
        selector.Items.Clear();
        selector.Visible = false;
        resultLabel.Visible = true;
        grid.DataSource = null;
        grid.Columns.Clear();
        grid.Visible = find.Enabled = export.Enabled = false;
        note.Visible = true;
        message.Text = text.ReplaceLineEndings();
        message.ForeColor = error ? PageStyle.Red : PageStyle.Muted;
        SetStatus(summary, message.ForeColor);
    }

    private void SetStatus(string text, Color color)
    {
        status.ToolTipText = status.Text = text;
        status.ForeColor = color;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ = current?.CancelAsync();
        base.Dispose(disposing);
    }
}
