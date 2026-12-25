namespace MyDBConsoleLite;

internal sealed partial class MainForm : Form
{
    private sealed record Target(Guid Id, string Schema = "", string Group = "", DbObject? Object = null, string? Query = null);
    private readonly LocalStore store;
    private readonly CancellationTokenSource closing = new();
    private readonly Dictionary<Guid, DbSession> sessions = [];
    private readonly Dictionary<(Guid, string), List<DbObject>> objects = [];
    private readonly HashSet<Guid> opening = [];
    private readonly HashSet<TreeNode> loading = [];
    private readonly TreeView tree = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false,
        BackColor = PageStyle.Light, ForeColor = PageStyle.Ink, LineColor = PageStyle.Line,
        ShowLines = false, ShowNodeToolTips = true, FullRowSelect = true, ItemHeight = 26, Indent = 16
    };
    private readonly TextBox search = new() { Dock = DockStyle.Fill, PlaceholderText = "筛选已加载的表、视图和查询" };
    private readonly TabControl tabs = new()
    {
        Dock = DockStyle.Fill, Padding = new Point(14, 6), ShowToolTips = true, HotTrack = true
    };
    private readonly Label welcome = new()
    {
        Dock = DockStyle.Fill, BackColor = Color.White, ForeColor = PageStyle.Muted,
        TextAlign = ContentAlignment.MiddleCenter,
        Text = "MyDBConsole Lite\n\n双击左侧连接，选择数据库后按 Ctrl+N 新建查询。\n双击表或视图浏览数据。"
    };
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripButton view = PageStyle.Button("查看", "显示或隐藏右侧信息和 DDL", PageStyle.Blue);
    private readonly SplitContainer area = new()
    {
        Size = new Size(980, 680), Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2,
        SplitterDistance = 670, SplitterWidth = 5, Panel1MinSize = 300, Panel2MinSize = 205, BackColor = PageStyle.Line
    };
    private readonly Inspector inspector;
    private Target? current;
    private int queryIndex;
    private Page? Active => tabs.SelectedTab as Page;

    public MainForm(LocalStore store)
    {
        SuspendLayout();
        this.store = store;
        Text = "MyDBConsole Lite";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(850, 520);
        ClientSize = new Size(1260, 780);
        BackColor = PageStyle.Light;
        ForeColor = PageStyle.Ink;
        var sidebar = new SplitContainer
        {
            Size = ClientSize, Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 252, SplitterWidth = 5, Panel1MinSize = 165, Panel2MinSize = 530, BackColor = PageStyle.Line
        };
        sidebar.Panel1.BackColor = PageStyle.Light;
        sidebar.Panel1.Padding = new Padding(5, 0, 3, 3);
        var filter = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(6, 7, 6, 5) };
        filter.Controls.Add(search);
        var searchDelay = new System.Windows.Forms.Timer { Interval = 180 };
        void UpdateTree()
        {
            searchDelay.Stop();
            foreach (var pair in objects)
                if (SchemaNode(pair.Key.Item1, pair.Key.Item2) is TreeNode node) FillSchema(node, pair.Value);
        }
        searchDelay.Tick += (_, _) => UpdateTree();
        Disposed += (_, _) => searchDelay.Dispose();
        search.TextChanged += (_, _) =>
        {
            searchDelay.Stop();
            // Clearing the filter must reveal targets synchronously for navigation.
            if (search.TextLength == 0) UpdateTree();
            else searchDelay.Start();
        };
        sidebar.Panel1.Controls.AddRange([tree, filter]);
        sidebar.Panel2.Controls.Add(area);
        area.Panel1.BackColor = Color.White;
        area.Panel1.Controls.AddRange([welcome, tabs]);
        inspector = new Inspector(ToggleInspector);
        area.Panel2.Controls.Add(inspector);
        area.Panel2Collapsed = true;

        ToolStripButton ActionButton(string title, string tip, Action action, Color? color = null)
        {
            var button = PageStyle.Button(title, tip, color ?? PageStyle.Blue);
            button.Click += (_, _) => action();
            return button;
        }

        view.Alignment = ToolStripItemAlignment.Right;
        view.Click += (_, _) => ToggleInspector();
        var bar = PageStyle.Bar(
            ActionButton("＋ 连接", "新建连接", () => _ = Guard(() => EditAsync(null)), PageStyle.Green),
            ActionButton("新建查询", "Ctrl+N", () => NewQuery()),
            ActionButton("打开", "打开 SQL 文件  Ctrl+O", OpenFile),
            ActionButton("保存", "保存查询  Ctrl+S", () => SaveActive(false)),
            ActionButton("另存为", "另存为 SQL 文件  Ctrl+Shift+S", () => SaveActive(true)),
            FavoriteMenu(),
            new ToolStripSeparator(),
            ActionButton("新建表", "设计数据表并生成 SQL", () => _ = Guard(() => DesignAsync(null)), PageStyle.Green),
            ActionButton("设计表", "修改选中表的字段并预览 SQL", () => _ = Guard(DesignSelectedAsync)),
            ActionButton("表", "当前库的表", () => Browse("表")),
            ActionButton("视图", "当前库的视图", () => Browse("视图")),
            ActionButton("查询", "已保存的查询", () => Browse("查询")),
            new ToolStripSeparator(),
            ActionButton("历史", "查看当前连接内的成功查询", ShowHistory),
            ActionButton("刷新", "刷新当前页或对象树  F5", () => _ = Guard(RefreshAsync)),
            ActionButton("关闭页", "关闭当前标签页  Ctrl+W", () => ClosePage(Active), PageStyle.Muted),
            ActionButton("检查更新", "检查 GitHub 发布的新版本", () => _ = Guard(CheckUpdatesAsync)), view);
        bar.Padding = new Padding(8, 8, 8, 8);
        var footer = new StatusStrip { BackColor = PageStyle.Light, ForeColor = PageStyle.Muted, SizingGrip = false };
        footer.Items.AddRange([status, new ToolStripStatusLabel("MyDBConsole Lite   0.5.0")]);
        Controls.AddRange([sidebar, bar, footer]);
        ConfigureTree();
        tabs.Click += (_, _) => ActivatedPage();
        tabs.SelectedIndexChanged += (_, _) => ActivatedPage();
        ConfigureTabs(tabs);
        ResumeLayout(true);
        Shown += async (_, _) =>
        {
            if (Screen.FromControl(this).WorkingArea.Width < Width || Screen.FromControl(this).WorkingArea.Height < Height)
                WindowState = FormWindowState.Maximized;
            var demo = Root(Guid.Empty, "本地示例");
            foreach (var entry in store.Entries)
                Root(entry.Profile.Id, PageStyle.Label(entry.Profile)).ForeColor = PageStyle.Tint(entry.Profile, PageStyle.Muted);
            status.Text = "双击连接以打开，右键可编辑连接";
            if (store.Entries.Count == 0) await Guard(() => ConnectAsync(demo));
        };
    }

    private async Task Guard(Func<Task> operation)
    {
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!closing.IsCancellationRequested) Warn(e.Message); }
    }

    private void Warn(string text) =>
        MessageBox.Show(this, text, "MyDBConsole Lite", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private void FocusTarget(Target? target)
    {
        current = target;
        DbSession? db = target == null ? null : sessions.GetValueOrDefault(target.Id);
        status.ForeColor = db == null ? PageStyle.Muted : PageStyle.Tint(db.Profile, PageStyle.Muted);
        status.Text = db == null ? "双击连接以打开，右键可编辑连接" :
            string.Join("   /   ", new[] { PageStyle.Label(db.Profile),
                    db.Profile.Kind == DbKind.SqlServer ? SqlServer.Database(db.Profile) : null, target?.Schema, target?.Object?.Name }
                .Where(s => !string.IsNullOrEmpty(s))) + (db.Profile.ReadOnly ? "    ·    只读" : "");
        inspector.Display(area.Panel2Collapsed ? null : db, area.Panel2Collapsed ? null : target?.Object);
    }

    private void ToggleInspector()
    {
        area.Panel2Collapsed = !area.Panel2Collapsed;
        view.Checked = !area.Panel2Collapsed;
        view.ForeColor = view.Checked ? Color.White : PageStyle.Blue;
        FocusTarget(current);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        switch (keys)
        {
            case Keys.Control | Keys.N: NewQuery(); return true;
            case Keys.Control | Keys.O: OpenFile(); return true;
            case Keys.Control | Keys.S: SaveActive(false); return true;
            case Keys.Control | Keys.Shift | Keys.S: SaveActive(true); return true;
            case Keys.Control | Keys.W: ClosePage(Active); return true;
            case Keys.F5: _ = Guard(RefreshAsync); return true;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        if (!CanClose(AllPages.ToArray())) { e.Cancel = true; return; }
        closing.Cancel();
        foreach (var page in detached.Keys.ToArray()) RemovePage(page);
        foreach (var session in sessions.Values) _ = session.DisposeAsync();
    }
}
