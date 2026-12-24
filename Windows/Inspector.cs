namespace MyDBConsoleLite;

internal sealed class Inspector : UserControl
{
    private readonly CodeEditor sql = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly DataGridView details = GridTools.Create();
    private readonly Label hint = new()
    {
        Dock = DockStyle.Fill, ForeColor = PageStyle.Muted, BackColor = PageStyle.Light,
        TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(12)
    };
    private readonly Label heading = new()
    {
        Dock = DockStyle.Top, AutoEllipsis = true, Height = 50, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(10, 2, 10, 2), ForeColor = PageStyle.Ink, UseMnemonic = false
    };
    private readonly ToolStripButton info = PageStyle.Button("信息", "对象信息", PageStyle.Blue);
    private readonly ToolStripButton ddl = PageStyle.Button("DDL", "查看定义", PageStyle.Blue);
    private readonly ToolStripButton copy = PageStyle.Button("复制", "复制 DDL", PageStyle.Blue);
    private readonly ToolStripButton refresh = PageStyle.Button("刷新", "刷新对象信息", PageStyle.Blue);
    private readonly ToolStrip toolbar;
    private CancellationTokenSource? reading;
    private DbSession? session;
    private DbObject? selected;
    private bool showSql;

    public Inspector(Action close)
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var hide = PageStyle.Button("×", "关闭查看面板", PageStyle.Muted);
        hide.Alignment = ToolStripItemAlignment.Right;
        hide.Click += (_, _) => close();
        info.Click += (_, _) => { showSql = false; _ = LoadAsync(); };
        ddl.Click += (_, _) => { showSql = true; _ = LoadAsync(); };
        refresh.Click += (_, _) => _ = LoadAsync();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(sql.Text); }
            catch (Exception error) { MessageBox.Show(this, error.Message, "未能复制 DDL"); }
        };
        toolbar = PageStyle.Bar(info, ddl, refresh, copy, hide);
        details.RowHeadersVisible = false;
        details.ColumnHeadersVisible = false;
        details.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        details.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        Controls.AddRange([hint, sql, details, heading, toolbar]);
        _ = LoadAsync();
    }

    public void Display(DbSession? db, DbObject? obj)
    {
        if (session == db && selected == obj) return;
        session = db;
        selected = obj;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        reading?.Cancel();
        var db = session;
        var obj = selected;
        bool valid = db != null && obj != null;
        info.Visible = ddl.Visible = refresh.Visible = heading.Visible = valid;
        copy.Visible = sql.Visible = details.Visible = false;
        hint.Visible = true;
        hint.Text = "选择表或视图以查看信息";
        sql.Clear();
        details.DataSource = null;
        if (db == null || obj == null) return;
        heading.Text = $"{obj.Name}\n{db.Profile.Name}  /  {obj.Schema}";
        info.Checked = !showSql;
        ddl.Checked = showSql;
        info.ForeColor = showSql ? PageStyle.Blue : Color.White;
        ddl.ForeColor = showSql ? Color.White : PageStyle.Blue;
        hint.Text = "正在读取…";
        using var source = new CancellationTokenSource();
        reading = source;
        try
        {
            if (showSql)
            {
                var definition = await db.DdlAsync(obj, source.Token);
                source.Token.ThrowIfCancellationRequested();
                sql.Dialect = db.Profile.Kind;
                sql.Text = definition;
                sql.Visible = copy.Visible = true;
            }
            else
            {
                var data = await db.InfoAsync(obj, source.Token);
                source.Token.ThrowIfCancellationRequested();
                GridTools.Bind(details, data);
                details.Columns[0].Width = LogicalToDeviceUnits(98);
                details.Columns[0].DefaultCellStyle.ForeColor = PageStyle.Muted;
                details.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                details.Visible = true;
            }
            hint.Visible = false;
        }
        catch (Exception error) { if (!source.IsCancellationRequested) hint.Text = error.Message; }
        finally { if (reading == source) reading = null; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) reading?.Cancel();
        base.Dispose(disposing);
    }
}
