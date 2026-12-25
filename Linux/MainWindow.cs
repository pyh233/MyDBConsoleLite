using System.Data;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace MyDBConsoleLite;

internal sealed partial class MainWindow : Window
{
    private readonly ComboBox profiles = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox schemas = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "选择数据库或架构" };
    private readonly TextBox search = new() { Watermark = "筛选名称或备注" };
    private readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private static readonly FuncDataTemplate<string> tableTemplate = ToolbarIcon.Table.ItemTemplate();
    private static readonly FuncDataTemplate<string> viewTemplate = ToolbarIcon.View.ItemTemplate();
    private static readonly FuncDataTemplate<string> queryTemplate = ToolbarIcon.Query.ItemTemplate();
    private readonly Dictionary<string, Button> categories = [];
    private readonly ListBox items = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TabControl tabs = new() { Background = Brushes.White, Padding = new Thickness(0) };
    private readonly TextBlock status = PageUi.Label("选择连接以开始");
    private readonly TextBlock context = PageUi.Label();
    private readonly Button connect = PageUi.Button("连接", "连接或断开所选数据库", PageUi.Green);
    private readonly Button edit = PageUi.Button("编辑", "修改连接");
    private readonly Button remove = PageUi.Button("移除", "移除本地连接配置");
    private readonly Button updates = PageUi.Button("检查更新", "检查 GitHub 上的最新正式版");
    private readonly Button createSchema = PageUi.Button("＋", "新建数据库或模式，生成 SQL", PageUi.Green);
    private readonly Button createTable = PageUi.Button("新建表", "设计字段及表选项，生成 SQL", PageUi.Green);
    private readonly Inspector inspector;
    private DbObject? inspected;
    private readonly TextBlock welcome = new()
    {
        Text = "MyDBConsole Lite\n\n连接数据库后，双击左侧对象浏览数据。\n按 Ctrl+N 打开 SQL 编辑器。",
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Foreground = PageUi.Muted, LineHeight = 24
    };
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Profile> saved = [];
    private sealed record Workspace(DbSession Session, string[] Schemas, int Schema, string Category,
        string Filter, TabItem[] Tabs, int SelectedTab, DbObject? Inspected, List<DbObject>? Catalog);
    private readonly Dictionary<Guid, Workspace> background = [];
    private readonly Dictionary<TabItem, CancellationTokenSource> listLoads = [];
    private CancellationTokenSource? catalogLoad;
    private bool updatingProfiles;
    private LocalStore? store;
    private DbSession? db;
    private List<DbObject> catalog = [];
    private string? catalogSchema;
    private string category = "表";
    private int number;
    private bool busy, switching, closed, confirmed, prompting;
    private string Schema => schemas.SelectedItem as string ?? "";
    private Profile? Selected => profiles.SelectedIndex > 0 && profiles.SelectedIndex <= saved.Count
        ? saved[profiles.SelectedIndex - 1] : null;
    private TabItem? Active => tabs.SelectedItem as TabItem;
    private sealed record Document(string Schema, string Title, string? SavedName = null, DbObject? Table = null);

    public MainWindow()
    {
        Title = "MyDBConsole Lite";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MyDBConsoleLite/App.png")));
        MinWidth = 920;
        MinHeight = 560;
        Width = 1230;
        Height = 760;
        Background = Brushes.White;
        Foreground = PageUi.Ink;
        FontSize = 14;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var newConnection = Action("＋ 连接", "新建连接", () => EditAsync(null), PageUi.Green);
        var inspect = PageUi.Button("查看", "显示或收起对象信息和 DDL", PageUi.Blue);
        static Border Divider() => new() { Width = 1, Height = 31, Margin = new Thickness(6, 0), Background = PageUi.Line };
        var primary = Row(
            ToolbarIcon.Connect.Attach(newConnection, true),
            ToolbarIcon.Query.Attach(Action("新建查询", "Ctrl+N", NewAsync), true),
            Divider(),
            ToolbarIcon.Open.Attach(Action("打开", "打开 SQL 文件  Ctrl+O", OpenFileAsync), true),
            ToolbarIcon.Save.Attach(Action("保存", "保存到本地查询  Ctrl+S", () => SaveAsync(false)), true),
            ToolbarIcon.Copy.Attach(Action("另存为", "保存 SQL 文件  Ctrl+Shift+S", () => SaveAsync(true)), true),
            Divider(),
            ToolbarIcon.Create.Attach(createTable, true),
            ToolbarIcon.Table.Attach(Action("表列表", "查看表统计和注释", ShowTablesAsync), true),
            ToolbarIcon.Refresh.Attach(Action("刷新", "刷新对象和当前表  F5", RefreshAsync), true),
            ToolbarIcon.Close.Attach(Action("关闭页", "Ctrl+W", () => CloseTabAsync(Active)), true));
        var secondary = Row(ToolbarIcon.Update.Attach(updates, true), ToolbarIcon.Inspect.Attach(inspect, true));
        context.HorizontalAlignment = HorizontalAlignment.Right;
        var bar = PageUi.Strip(PageUi.Columns("Auto,*,Auto", primary, context, secondary));
        updates.Click += (_, _) => Run(CheckUpdatesAsync);
        bar.Padding = new Thickness(10, 6);
        connect.Click += (_, _) => Run(() => ChangeConnectionAsync(null));
        edit.Click += (_, _) => Run(() => EditAsync(Selected));
        remove.Click += (_, _) => Run(RemoveAsync);
        foreach (var button in new[] { connect, edit, remove, createSchema }) PageUi.Flat(button);
        foreach (var picker in new[] { profiles, schemas }) PageUi.StylePicker(picker);
        search.Background = Brushes.White;
        search.BorderBrush = PageUi.Line;
        search.CornerRadius = new CornerRadius(5);
        search.MinHeight = 30;
        search.FontSize = 13;
        search.InnerLeftContent = new Border { Padding = new Thickness(8, 0, 0, 0), Child = ToolbarIcon.Find.Make() };
        var actions = Row(connect, edit, remove);
        var groups = PageUi.Columns("*,*,*,1.25*", Group("表"), Group("视图"), Group("查询"), Group("收藏夹"));
        groups.ColumnSpacing = 2;
        var side = new StackPanel { Spacing = 8, Margin = new Thickness(12, 14, 12, 6) };
        side.Children.Add(new TextBlock { Text = "连接", FontWeight = FontWeight.SemiBold });
        side.Children.Add(profiles);
        side.Children.Add(actions);
        createSchema.Click += (_, _) => Run(CreateSchemaAsync);
        createTable.Click += (_, _) => Run(() => DesignAsync(null));
        var database = PageUi.Columns("*,Auto", schemas, createSchema);
        database.ColumnSpacing = 0;
        side.Children.Add(database);
        side.Children.Add(groups);
        side.Children.Add(search);
        var navigation = PageUi.Rows("Auto,*", side, items);
        navigation.Background = PageUi.Light;
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("256,4,*,0,0") };
        body.ColumnDefinitions[0].MinWidth = 218;
        body.ColumnDefinitions[2].MinWidth = 390;
        var splitter = new GridSplitter { Background = PageUi.Line, ResizeDirection = GridResizeDirection.Columns };
        var work = new Grid { Children = { tabs, welcome } };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(work, 2);
        body.Children.Add(navigation);
        body.Children.Add(splitter);
        body.Children.Add(work);
        var divider = new GridSplitter
        {
            Background = PageUi.Line, ResizeDirection = GridResizeDirection.Columns, IsVisible = false
        };
        void FitPanels(double width)
        {
            // Keep the center usable when the window shrinks after either splitter was dragged.
            var left = body.ColumnDefinitions[0];
            var right = body.ColumnDefinitions[4];
            double available = width - body.ColumnDefinitions[2].MinWidth - (divider.IsVisible ? 8 : 4);
            left.MaxWidth = Math.Max(left.MinWidth, available - right.MinWidth);
            right.MaxWidth = Math.Max(right.MinWidth, available - Math.Min(left.Width.Value, left.MaxWidth));
        }
        body.SizeChanged += (_, e) => FitPanels(e.NewSize.Width);
        splitter.DragCompleted += (_, _) => FitPanels(body.Bounds.Width);
        void SetInspector(bool show)
        {
            inspector!.IsVisible = divider.IsVisible = show;
            PageUi.Select(inspect, show);
            body.ColumnDefinitions[3].Width = new GridLength(show ? 4 : 0);
            body.ColumnDefinitions[4].MinWidth = show ? 215 : 0;
            body.ColumnDefinitions[4].Width = new GridLength(show ? 280 : 0);
            FitPanels(body.Bounds.Width);
            inspector.Display(show ? db : null, show ? inspected : null);
        }
        inspector = new Inspector(() => SetInspector(false)) { IsVisible = false };
        inspect.Click += (_, _) => SetInspector(!inspector.IsVisible);
        Grid.SetColumn(divider, 3);
        Grid.SetColumn(inspector, 4);
        body.Children.Add(divider);
        body.Children.Add(inspector);
        Content = PageUi.Rows("Auto,*,Auto", bar, body,
            new Border { Background = PageUi.Light, Padding = new Thickness(10, 7), Child = status });
        profiles.ItemTemplate = new FuncDataTemplate<Profile>((p, _) =>
        {
            var label = PageUi.Label();
            if (p == null) return label;
            label.Foreground = PageUi.Ink;
            string state = db?.Profile.Id == p.Id || background.ContainsKey(p.Id) ? "✓ " : "";
            ProfileLabels.Set(label, p, state + ProfileLabels.Name(p));
            return label;
        });
        ToolTip.SetTip(profiles, "✓ 表示已连接。切换连接时会保留查询和表页。");
        profiles.SelectionChanged += (_, _) =>
        {
            if (!updatingProfiles && !busy && profiles.SelectedIndex >= 0) SwitchProfile();
        };
        schemas.SelectionChanged += (_, _) =>
        {
            if (!switching) Run(LoadAsync);
        };
        search.TextChanged += (_, _) =>
        {
            searchDelay.Stop();
            if (!closed) searchDelay.Start();
        };
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); RenderItems(); };
        items.SelectionChanged += (_, _) =>
        {
            if (items.SelectedItem is ListBoxItem selected) Inspect(selected.Tag as DbObject);
        };
        items.DoubleTapped += (_, _) => OpenItem();
        items.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenItem(); };
        tabs.SelectionChanged += (_, e) =>
        {
            if (switching || e.Source != tabs) return;
            welcome.IsVisible = tabs.Items.Count == 0;
            if (Active?.Tag is Document d && schemas.Items.Contains(d.Schema)) schemas.SelectedItem = d.Schema;
            TrimResults();
            Inspect((Active?.Tag as Document)?.Table);
            UpdateActions();
        };
        KeyDown += Shortcut;
        Opened += (_, _) => Run(async () =>
        {
            store = new LocalStore();
            Profiles(Guid.Empty);
            if (saved.Count == 0) await ChangeConnectionAsync(null);
        });
        Closing += (_, e) =>
        {
            if (confirmed || !NeedsConfirmation() && !background.Values.Any(w => w.Tabs.Any(NeedsConfirmation)) &&
                !detached.Keys.Any(NeedsConfirmation)) return;
            e.Cancel = true;
            if (prompting) return;
            prompting = true;
            Run(async () =>
            {
                confirmed = await ConfirmCloseAsync();
                prompting = false;
                if (confirmed) Close();
            });
        };
        Closed += (_, _) =>
        {
            closed = true;
            searchDelay.Stop();
            _ = lifetime.CancelAsync();
            inspector.Display(null, null);
            foreach (var tab in detached.Keys.ToArray()) CloseDetached(tab);
            foreach (var tab in tabs.Items.OfType<TabItem>()) Stop(tab);
            if (db != null) _ = db.DisposeAsync();
            foreach (var workspace in background.Values)
            {
                foreach (var tab in workspace.Tabs) Stop(tab);
                _ = workspace.Session.DisposeAsync();
            }
        };
        UpdateActions();
    }

    private void Inspect(DbObject? table)
    {
        inspected = table;
        if (inspector.IsVisible) inspector.Display(db, table);
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        foreach (var control in children) row.Children.Add(control);
        return row;
    }

    private Button Action(string text, string tip, Func<Task> action, IBrush? brush = null)
    {
        var button = PageUi.Button(text, tip, brush);
        button.Click += (_, _) => Run(action);
        return button;
    }

    private Button Group(string title)
    {
        var button = PageUi.Button(title, title == "查询" ? "保存在本机的查询" : title, PageUi.Blue);
        categories.Add(title, button);
        PageUi.Flat(button);
        button.Padding = new Thickness(2, 4);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Click += (_, _) => { category = title; Inspect(null); RenderItems(); };
        return button;
    }

    private async void Run(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!closed) await Dialogs.AlertAsync(this, "MyDBConsole Lite", error.Message);
        }
    }

    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        Func<Task>? action = (e.Key, e.KeyModifiers) switch
        {
            (Key.N, KeyModifiers.Control) => NewAsync,
            (Key.O, KeyModifiers.Control) => OpenFileAsync,
            (Key.S, KeyModifiers.Control) => () => SaveAsync(false),
            (Key.S, KeyModifiers.Control | KeyModifiers.Shift) => () => SaveAsync(true),
            (Key.W, KeyModifiers.Control) => () => CloseTabAsync(Active),
            (Key.F5, KeyModifiers.None) => RefreshAsync,
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        Run(action);
    }

    private void Profiles(Guid selected)
    {
        updatingProfiles = true;
        saved.Clear();
        saved.AddRange(store!.Entries);
        profiles.ItemsSource = new[] { new Profile { Id = Guid.Empty, Kind = DbKind.SQLite, Name = "本地示例" } }
            .Concat(saved).ToArray();
        profiles.SelectedIndex = saved.FindIndex(p => p.Id == selected) + 1;
        updatingProfiles = false;
        UpdateActions();
    }

    private void HideWorkspace()
    {
        if (db != null)
            background.Add(db.Profile.Id, new Workspace(db, schemas.Items.OfType<string>().ToArray(),
                schemas.SelectedIndex, category, search.Text ?? "", tabs.Items.OfType<TabItem>().ToArray(),
                tabs.SelectedIndex, inspected, catalogSchema == Schema ? catalog : null));
        db = null;
        _ = catalogLoad?.CancelAsync();
        Inspect(null);
        // Unfocus the last editor before the visual tree is removed.
        if (tabs.ItemCount > 0) search.Focus();
        tabs.Items.Clear();
        schemas.ItemsSource = null;
        items.ItemsSource = null;
        catalog = [];
        catalogSchema = null;
        category = "表";
        search.Text = "";
        welcome.IsVisible = true;
    }

    private void SwitchProfile()
    {
        var id = Selected?.Id ?? Guid.Empty;
        if (db?.Profile.Id == id) return;
        switching = true;
        try
        {
            HideWorkspace();
            if (background.Remove(id, out var workspace))
            {
                db = workspace.Session;
                schemas.ItemsSource = workspace.Schemas;
                schemas.SelectedIndex = workspace.Schema;
                category = workspace.Category;
                search.Text = workspace.Filter;
                if (workspace.Catalog != null)
                {
                    catalog = workspace.Catalog;
                    catalogSchema = Schema;
                    RenderItems();
                }
                foreach (var tab in workspace.Tabs) tabs.Items.Add(tab);
                tabs.SelectedIndex = workspace.SelectedTab;
                welcome.IsVisible = tabs.ItemCount == 0;
                Inspect(workspace.Inspected);
            }
            status.Text = db == null ? "点「连接」打开所选数据库" : "请选择数据库或架构";
        }
        finally { switching = false; UpdateActions(); }
        TrimResults();
        if (db != null) Run(LoadAsync);
    }

    private void HighlightCategory()
    {
        foreach (var (name, button) in categories) PageUi.Select(button, category == name);
    }

    private void UpdateActions()
    {
        HighlightCategory();
        profiles.IsEnabled = !busy;
        connect.Content = db == null ? "连接" : "断开";
        connect.IsEnabled = !busy && profiles.SelectedIndex >= 0;
        edit.IsEnabled = remove.IsEnabled = !busy && db == null && Selected != null;
        schemas.IsEnabled = db != null && !busy;
        createSchema.IsVisible = db is { Profile.ReadOnly: false } && db.Profile.Kind != DbKind.SQLite;
        createSchema.IsEnabled = !busy;
        createTable.IsEnabled = !busy && db is { Profile.ReadOnly: false } && Schema.Length > 0;
        ProfileLabels.Set(context, db?.Profile, db == null ? "" : ProfileLabels.Location(db.Profile, Schema));
    }

    private async Task EditAsync(Profile? profile)
    {
        if (busy || store == null) return;
        var dialog = new ConnectionDialog(profile);
        if (await dialog.ShowDialog<DbSession?>(this) is not { } connected) return;
        await ChangeConnectionAsync(connected, dialog.TakeSecret());
    }

    private async Task CheckUpdatesAsync()
    {
        if (!updates.IsEnabled) return;
        updates.IsEnabled = false;
        updates.Content = "检查中…";
        try
        {
            var (available, message) = await Updates.CheckAsync(lifetime.Token);
            if (closed) return;
            if (!available)
                await Dialogs.AlertAsync(this, "检查更新", message);
            else if (await Dialogs.ConfirmAsync(this, "检查更新", message + "\n\n在浏览器中打开 GitHub 发布页？"))
                Process.Start(new ProcessStartInfo(Updates.LatestUrl) { UseShellExecute = true });
        }
        catch (Exception) when (closed) { }
        catch (Exception error)
        {
            await Dialogs.AlertAsync(this, "检查更新失败", error.Message);
        }
        finally
        {
            updates.Content = "检查更新";
            updates.IsEnabled = true;
        }
    }

    private async Task RemoveAsync()
    {
        if (db != null || Selected is not { } profile) return;
        if (!await Dialogs.ConfirmAsync(this, "移除连接", $"移除“{ProfileLabels.Name(profile)}”和本地保存的查询？数据库本身将保留。")) return;
        store!.Remove(profile.Id);
        Profiles(Guid.Empty);
        SwitchProfile();
        await SecretStore.RemoveAsync(profile, lifetime.Token);
    }

    private async Task SaveProfileAsync(Profile profile, string? secret)
    {
        var old = saved.SingleOrDefault(p => p.Id == profile.Id);
        store!.Save(profile);
        try
        {
            if (profile.SavePassword && secret != null)
            {
                try { await SecretStore.SaveAsync(profile, secret, lifetime.Token); }
                catch (IOException error)
                {
                    profile = profile with { SavePassword = false };
                    store.Save(profile);
                    await Dialogs.AlertAsync(this, "密码未保存", error.Message);
                }
            }
            if (old is { SavePassword: true } && (!profile.SavePassword || SecretStore.Key(old) != SecretStore.Key(profile)))
            {
                try { await SecretStore.RemoveAsync(old, lifetime.Token); }
                catch (IOException error) { await Dialogs.AlertAsync(this, "清理密钥环", error.Message); }
            }
        }
        finally { Profiles(db?.Profile.Id ?? profile.Id); }
    }

    private async Task ChangeConnectionAsync(DbSession? connected, string? secret = null)
    {
        if (connected == null && db != null) { await DisconnectAsync(); return; }
        if (busy || store == null || closed)
        {
            if (connected != null) await connected.DisposeAsync();
            return;
        }
        busy = true;
        UpdateActions();
        var opening = connected;
        try
        {
            var p = Selected;
            if (opening == null && p != null)
            {
                string? password = p.Kind == DbKind.SQLite ? "" : await SecretStore.LookupAsync(p, lifetime.Token);
                password ??= await Dialogs.PromptAsync(this, $"密码  ·  {p.User} @ {p.Host}", "", true);
                if (password == null) return;
                status.Text = $"正在连接 {p.Name}…";
                try { opening = await DbSession.OpenAsync(p, password, lifetime.Token); }
                catch (Exception error) when (password.Length > 0 && !closed)
                {
                    await Dialogs.AlertAsync(this, "无法连接", error.Message.Replace(password, "••••"));
                    return;
                }
            }
            opening ??= await DbSession.DemoAsync(lifetime.Token);
            var names = await opening.SchemasAsync(lifetime.Token);
            if (closed) return;
            if (connected != null)
            {
                await SaveProfileAsync(connected.Profile, secret);
                if (closed) return;
            }
            switching = true;
            if (db != null) HideWorkspace();
            db = opening;
            Profiles(db.Profile.Id);
            schemas.ItemsSource = names;
            schemas.SelectedIndex = names.Count == 0 || db.Profile.Kind == DbKind.MySql &&
                db.Profile.Database.Length == 0 && names.Count > 1 ? -1 : 0;
            switching = false;
            TrimResults();
            if (Schema.Length == 0)
            {
                status.Text = names.Count == 0 ? "当前连接没有可用的数据库或架构" : "请选择数据库后继续";
                return;
            }
            await LoadAsync();
            if (db.Profile.Id == Guid.Empty && tabs.Items.Count == 0 && !closed)
            {
                var page = AddQuery("""
                    SELECT order_no AS 订单号, name AS 客户, city AS 城市,
                           status AS 状态, amount AS 金额, created_at AS 下单时间
                    FROM order_details
                    ORDER BY created_at DESC
                    LIMIT 100;
                    """, "示例查询");
                _ = page.RunAsync();
            }
        }
        finally
        {
            if (opening != null && db != opening) await opening.DisposeAsync();
            switching = busy = false;
            UpdateActions();
        }
    }

    private async Task<bool> DisconnectAsync()
    {
        if (busy || db is not { } target) return false;
        // A detached window may close while the confirmation is open. Pin the session
        // first so returning a tab cannot redirect the disconnect to another profile.
        busy = true;
        UpdateActions();
        try
        {
            if (NeedsConfirmation() && !await ConfirmCloseAsync(ProfileLabels.Name(target.Profile))) return false;
            if (closed || db != target) return false;
            foreach (var tab in detached.Where(p => p.Value.Session == target).Select(p => p.Key).ToArray())
                CloseDetached(tab);
            db = null;
            foreach (var tab in tabs.Items.OfType<TabItem>()) Stop(tab);
            switching = true;
            HideWorkspace();
            switching = false;
            Profiles(target.Profile.Id);
            status.Text = "已断开。选择其他连接或新建连接。";
            await target.DisposeAsync();
            return true;
        }
        finally { switching = busy = false; UpdateActions(); }
    }

    private async Task<bool> LoadAsync()
    {
        // Native ODBC cancellation may block while the driver finishes an operation.
        _ = catalogLoad?.CancelAsync();
        var session = db;
        string schema = Schema;
        if (catalogSchema != schema)
        {
            catalog = [];
            catalogSchema = null;
            if (category is "查询" or "收藏夹") RenderItems();
            else items.ItemsSource = null;
        }
        if (inspected?.Schema != schema) Inspect(null);
        UpdateActions();
        if (closed || session == null || schema.Length == 0) return false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        catalogLoad = request;
        status.Text = catalogSchema == schema ? "正在刷新对象…" : "正在加载对象…";
        try
        {
            var list = await session.ObjectsAsync(schema, request.Token);
            if (closed || request.IsCancellationRequested || session != db || Schema != schema) return false;
            catalog = list;
            catalogSchema = schema;
            RenderItems();
            if (inspected is { } prior && prior.Schema == schema)
                Inspect(catalog.FirstOrDefault(t => t.Name == prior.Name && t.IsView == prior.IsView));
            return true;
        }
        catch (Exception) when (request.IsCancellationRequested) { return false; }
        finally { if (catalogLoad == request) catalogLoad = null; }
    }

    private IEnumerable<SavedQuery> Queries(string schema) =>
        store!.Queries.Where(q => q.Connection == db?.Profile.Id && q.Schema == schema);

    private void NavigationContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBoxItem { ContextMenu: null } row || db == null || !items.Items.Contains(row)) return;
        if (row.Tag is DbObject { IsView: false } table && !db.Profile.ReadOnly)
            row.ContextMenu = TableMenu(db, table);
        else if (row.Tag is SavedQuery query)
        {
            var delete = new MenuItem { Header = "移除查询" };
            delete.Click += (_, _) => Run(async () =>
            {
                if (!await Dialogs.ConfirmAsync(this, "移除查询", $"删除本机保存的查询「{query.Name}」？")) return;
                if (closed || !store!.Queries.Contains(query)) return;
                store.Remove(query);
                // A deleted name can immediately be reused. Open editors must no longer
                // resolve to that name, even when detached or in a background workspace.
                foreach (var tab in AllTabs())
                {
                    if (tab.Content is not QueryPage page || tab.Tag is not Document doc ||
                        doc.SavedName != query.Name || doc.Schema != query.Schema ||
                        SessionOf(tab)?.Profile.Id != query.Connection) continue;
                    tab.Tag = doc with { SavedName = null };
                    page.Dirty = true;
                }
                RenderItems();
            });
            row.ContextMenu = new ContextMenu { Items = { delete } };
        }
        if (row.ContextMenu == null) return;
        row.ContextRequested -= NavigationContext;
        e.Handled = true;
        row.ContextMenu.Open(row);
    }

    private void RenderItems()
    {
        searchDelay.Stop();
        HighlightCategory();
        if (category == "收藏夹") { RenderFavorites(); return; }
        if (db == null || Schema.Length == 0) { items.ItemsSource = null; return; }
        string filter = search.Text?.Trim() ?? "";
        bool Fits(string s) => s.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var data = new List<ListBoxItem>();
        void Add(string name, string tip, object target)
        {
            var row = new ListBoxItem
            {
                Content = name,
                ContentTemplate = target is SavedQuery ? queryTemplate : category == "视图" ? viewTemplate : tableTemplate,
                MinHeight = 30, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Tag = target, Padding = new Thickness(12, 5), FontSize = 13
            };
            ToolTip.SetTip(row, tip == "" ? name : name + "\n" + tip);
            if (target is SavedQuery || target is DbObject { IsView: false } && !db.Profile.ReadOnly)
                row.ContextRequested += NavigationContext;
            data.Add(row);
        }
        if (category == "查询")
        {
            foreach (var query in Queries(Schema).Where(q => Fits(q.Name))) Add(query.Name, "", query);
        }
        else foreach (var obj in catalog.Where(o => o.IsView == (category == "视图") && (Fits(o.Name) || Fits(o.Comment))))
            Add(obj.Name, obj.Comment, obj);
        object? prior = (items.SelectedItem as ListBoxItem)?.Tag;
        items.ItemsSource = data;
        if (prior != null) items.SelectedItem = data.FirstOrDefault(item => Equals(item.Tag, prior));
        status.Text = $"{ProfileLabels.Location(db.Profile, Schema)}   /   {category}    ·    {data.Count:N0} 项" +
            (category == "查询" && data.Count == 0 ? "    新建查询后可按 Ctrl+S 保存" : "");
    }

    private void OpenItem()
    {
        if (items.SelectedItem is not ListBoxItem item) return;
        if (item.Tag is Favorite favorite) { Run(() => OpenFavoriteAsync(favorite)); return; }
        if (db == null) return;
        if (item.Tag is DbObject table) Run(() => OpenTableAsync(table));
        if (item.Tag is SavedQuery query)
        {
            var tab = SessionTabs().FirstOrDefault(t => t.Tag is Document d &&
                d.Schema == query.Schema && d.SavedName == query.Name);
            if (tab != null) FocusTab(tab);
            else AddQuery(query.Sql, query.Name, query.Name);
        }
    }

    private void RequireDatabase()
    {
        if (db == null || Schema.Length == 0) throw new InvalidOperationException("请连接并选择数据库或架构。");
    }

    private TabItem AddTab(Document doc, Control body)
    {
        var tab = new TabItem { Content = body, Tag = doc, Padding = new Thickness(10, 6) };
        var title = new TextBlock { FontSize = 13, Foreground = PageUi.Ink, MaxWidth = 195, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        void UpdateTitle()
        {
            if (tab.Tag is not Document current) return;
            title.Text = (body is QueryPage { Dirty: true } ? "● " : "") + current.Title;
            ToolTip.SetTip(title, $"{current.Schema}  /  {current.Title}");
        }
        if (body is QueryPage query)
        {
            query.DirtyChanged += UpdateTitle;
            query.ResultsLoaded += TrimResults;
        }
        if (body is TablePage page) page.ResultsLoaded += TrimResults;
        UpdateTitle();
        var close = Action("×", "关闭", () => CloseTabAsync(tab));
        close.Padding = new Thickness(5, 0);
        close.MinHeight = 21;
        close.Background = Brushes.Transparent;
        close.BorderThickness = new Thickness(0);
        var icon = body is QueryPage ? ToolbarIcon.Query : doc.Table is { IsView: true } ? ToolbarIcon.View : ToolbarIcon.Table;
        var header = Row(icon.Make(), title, close);
        header.Margin = new Thickness(2, 4);
        tab.Header = header;
        tab.ContextMenu = TabMenu(tab);
        tabs.Items.Add(tab);
        tabs.SelectedItem = tab;
        welcome.IsVisible = false;
        return tab;
    }

    private QueryPage AddQuery(string sql, string? name = null, string? savedName = null, bool allowEmptySchema = false)
    {
        if (!allowEmptySchema || db == null) RequireDatabase();
        var source = db!;
        string schema = Schema;
        var page = new QueryPage(source, schema, sql);
        page.HistoryRequested += text =>
        {
            if (!ActivateSession(source)) return;
            if (schema != "") schemas.SelectedItem = schema;
            AddQuery(text, "历史查询", allowEmptySchema: allowEmptySchema);
        };
        AddTab(new Document(schema, name ?? $"查询 {++number}", savedName), page);
        return page;
    }

    private Task NewAsync()
    {
        AddQuery("");
        return Task.CompletedTask;
    }

    private async Task OpenFileAsync()
    {
        RequireDatabase();
        var source = db;
        string schema = Schema;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开 SQL 文件", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SQL") { Patterns = ["*.sql"] }, FilePickerFileTypes.All]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        string sql = await reader.ReadToEndAsync(lifetime.Token);
        if (source == db && schema == Schema && !closed) AddQuery(sql, file.Name);
    }

    private async Task SaveAsync(bool file, TabItem? target = null)
    {
        if ((target ?? Active) is not { Content: QueryPage query, Tag: Document doc } tab || SessionOf(tab) is not { } source)
            throw new InvalidOperationException("请先打开查询编辑器。");
        var owner = detached.GetValueOrDefault(tab)?.Window ?? this;
        if (file)
        {
            using var destination = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存 SQL 文件", DefaultExtension = "sql", ShowOverwritePrompt = true,
                SuggestedFileName = Path.GetFileNameWithoutExtension(doc.Title) + ".sql"
            });
            if (destination == null) return;
            string text = query.Sql;
            await FileOutput.WriteAsync(destination, output =>
            {
                using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
                writer.Write(text);
            });
            status.Text = $"已导出 {destination.Name}";
            if (doc.SavedName == null && text == query.Sql) query.Dirty = false;
            return;
        }
        string? name = doc.SavedName ?? (await Dialogs.PromptAsync(owner, "保存本地查询", doc.Title))?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (SessionOf(tab) != source) return;
        if (doc.SavedName == null && store!.Queries.Any(q => q.Connection == source.Profile.Id && q.Schema == doc.Schema && q.Name == name))
            throw new InvalidOperationException("同名查询已存在，请选择其他名称。");
        store!.Save(new SavedQuery(source.Profile.Id, doc.Schema, name, query.Sql));
        tab.Tag = doc with { Title = name, SavedName = name };
        query.Dirty = false;
        if (owner != this) owner.Title = $"{name}  ·  {ProfileLabels.Location(source.Profile, doc.Schema)}";
        if (tab.Header is StackPanel header && header.Children.OfType<TextBlock>().FirstOrDefault() is { } title)
        {
            title.Text = name;
            ToolTip.SetTip(title, $"{doc.Schema}  /  {name}");
        }
        RenderItems();
        status.Text = $"已保存到 {doc.Schema} 的本地查询  ·  {name}";
    }

    private async Task OpenTableAsync(DbObject table)
    {
        if (db == null) return;
        var tab = SessionTabs().FirstOrDefault(t => t.Tag is Document d &&
            d.Schema == table.Schema && d.Table?.Name == table.Name);
        if (tab != null) { FocusTab(tab); return; }
        var source = db;
        var page = new TablePage(source, table);
        page.DesignRequested += () => { if (ActivateSession(source)) Run(() => DesignAsync(table)); };
        AddTab(new Document(table.Schema, table.Name, Table: table), page);
        await page.ReloadAsync();
    }

    private async Task DesignAsync(DbObject? table)
    {
        RequireDatabase();
        var source = db!;
        if (source.Profile.ReadOnly) throw new InvalidOperationException("只读连接不能修改表结构。");
        string schema = table?.Schema ?? Schema;
        if (schema != Schema) schemas.SelectedItem = schema;
        var design = await source.DesignerAsync(schema, table, lifetime.Token);
        if (source != db || schema != Schema || closed) return;
        var dialog = new TableDesigner(design, source.Profile.Kind, schema, table == null);
        string? sql = await dialog.ShowDialog<string?>(this);
        if (sql != null) Preview(source, schema, (table == null ? "新建 · " : "设计 · ") + design.Name, sql);
    }

    private async Task ShowTablesAsync()
    {
        RequireDatabase();
        var schema = Schema;
        var source = db!;
        var tab = SessionTabs().FirstOrDefault(t =>
            t.Content is DataGrid && t.Tag is Document d && d.Schema == schema);
        if (tab == null)
        {
            var grid = ResultsGrid.Create();
            DbObject? SelectedTable() => grid.SelectedItem is DataRow row
                ? (source == db ? catalog.FirstOrDefault(o => o.Schema == schema && o.Name == $"{row[0]}") : null) ??
                    new DbObject(schema, $"{row[0]}", false, "")
                : null;
            grid.SelectionChanged += (_, _) =>
            {
                if (Active?.Content == grid) Inspect(SelectedTable());
            };
            grid.DoubleTapped += (_, _) =>
            {
                if (SelectedTable() is { } table && ActivateSession(source)) Run(() => OpenTableAsync(table));
            };
            tab = AddTab(new Document(schema, "表 · " + schema), grid);
        }
        else FocusTab(tab);
        if (listLoads.TryGetValue(tab, out var prior)) _ = prior.CancelAsync();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        listLoads[tab] = request;
        try
        {
            var data = await source.ObjectListAsync(schema, request.Token);
            if (!closed && !request.IsCancellationRequested && SessionOf(tab) == source)
            {
                ResultsGrid.Bind((DataGrid)tab.Content!, data);
                TrimResults();
            }
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        finally { if (listLoads.GetValueOrDefault(tab) == request) listLoads.Remove(tab); }
    }

    private async Task RefreshAsync()
    {
        RequireDatabase();
        var source = db;
        string schema = Schema;
        if (Active?.Content is TablePage table) await table.ReloadAsync();
        else if (Active?.Content is DataGrid && Active.Tag is Document doc && doc.Schema == Schema)
            await ShowTablesAsync();
        if (source != db || Schema != schema || closed) return;
        await LoadAsync();
        if (source == db && Schema == schema && inspector.IsVisible && !closed) inspector.Reload();
    }

    private bool NeedsConfirmation() => SessionTabs().Any(NeedsConfirmation);
    private static bool NeedsConfirmation(TabItem tab) => tab.Content is QueryPage { Dirty: true } or QueryPage { IsRunning: true }
        or TablePage { IsRunning: true };
    private Task<bool> ConfirmCloseAsync(string? connection = null) =>
        Dialogs.ConfirmAsync(this, connection == null ? "关闭查询" : $"断开连接  ·  {connection}",
        "仍有未保存的 SQL 或正在执行的操作。继续将放弃未保存的修改，并请求停止操作。已执行的修改可能仍然有效。");

    private void Stop(TabItem tab)
    {
        if (listLoads.Remove(tab, out var request)) _ = request.CancelAsync();
        if (tab.Content is QueryPage q) q.Stop();
        if (tab.Content is TablePage t) t.Stop();
    }

    private Task CloseTabAsync(TabItem? tab) => tab == null ? Task.CompletedTask : CloseTabsAsync([tab]);
}
