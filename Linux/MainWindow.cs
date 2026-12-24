using System.Data;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace MyDBConsoleLite;

internal sealed class MainWindow : Window
{
    private readonly ComboBox profiles = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox schemas = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "选择数据库或架构" };
    private readonly TextBox search = new() { Watermark = "筛选名称或备注" };
    private readonly ListBox items = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TabControl tabs = new() { Background = Brushes.White };
    private readonly TextBlock status = PageUi.Label("选择连接以开始");
    private readonly TextBlock context = PageUi.Label();
    private readonly Button connect = PageUi.Button("连接", "连接或断开所选数据库", PageUi.Green);
    private readonly Button edit = PageUi.Button("编辑", "修改连接");
    private readonly Button remove = PageUi.Button("移除", "移除本地连接配置");
    private readonly TextBlock welcome = new()
    {
        Text = "MyDBConsole Lite\n\n连接数据库后，双击左侧对象浏览数据。\n按 Ctrl+N 打开 SQL 编辑器。",
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Foreground = PageUi.Muted, LineHeight = 24
    };
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Profile> saved = [];
    private LocalStore? store;
    private DbSession? db;
    private List<DbObject> catalog = [];
    private string category = "表";
    private int revision, number;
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
        var bar = PageUi.Bar(context, newConnection,
            Action("新建查询", "Ctrl+N", NewAsync, PageUi.Blue),
            Action("打开", "打开 SQL 文件  Ctrl+O", OpenFileAsync),
            Action("保存", "保存到本地查询  Ctrl+S", () => SaveAsync(false)),
            Action("另存为", "保存 SQL 文件  Ctrl+Shift+S", () => SaveAsync(true)),
            Action("表列表", "查看表统计和注释", ShowTablesAsync, PageUi.Blue),
            Action("刷新", "刷新对象和当前表  F5", RefreshAsync),
            Action("关闭页", "Ctrl+W", () => CloseTabAsync(Active)));
        bar.Padding = new Thickness(12, 10);
        connect.Click += (_, _) => Run(() => ChangeConnectionAsync(null));
        edit.Click += (_, _) => Run(() => EditAsync(Selected));
        remove.Click += (_, _) => Run(RemoveAsync);
        var actions = Row(connect, edit, remove);
        var groups = Row(Group("表"), Group("视图"), Group("查询"));
        var side = new StackPanel { Spacing = 8, Margin = new Thickness(12, 14, 12, 6) };
        side.Children.Add(new TextBlock { Text = "连接", FontWeight = FontWeight.SemiBold });
        side.Children.Add(profiles);
        side.Children.Add(actions);
        side.Children.Add(schemas);
        side.Children.Add(groups);
        side.Children.Add(search);
        var navigation = PageUi.Rows("Auto,*", side, items);
        navigation.Background = PageUi.Light;
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("256,5,*") };
        body.ColumnDefinitions[0].MinWidth = 218;
        body.ColumnDefinitions[2].MinWidth = 570;
        var splitter = new GridSplitter { Background = PageUi.Line, ResizeDirection = GridResizeDirection.Columns };
        var work = new Grid { Children = { tabs, welcome } };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(work, 2);
        body.Children.Add(navigation);
        body.Children.Add(splitter);
        body.Children.Add(work);
        Content = PageUi.Rows("Auto,*,Auto", bar, body,
            new Border { Background = PageUi.Light, Padding = new Thickness(10, 7), Child = status });
        profiles.SelectionChanged += (_, _) => UpdateActions();
        schemas.SelectionChanged += (_, _) =>
        {
            if (!switching) Run(LoadAsync);
        };
        search.TextChanged += (_, _) => RenderItems();
        items.DoubleTapped += (_, _) => OpenItem();
        items.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenItem(); };
        tabs.SelectionChanged += (_, _) =>
        {
            welcome.IsVisible = tabs.Items.Count == 0;
            if (Active?.Tag is Document d && schemas.Items.Contains(d.Schema)) schemas.SelectedItem = d.Schema;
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
            if (confirmed || !NeedsConfirmation()) return;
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
            lifetime.Cancel();
            foreach (var tab in tabs.Items.OfType<TabItem>()) Stop(tab);
            if (db != null) _ = db.DisposeAsync();
        };
        UpdateActions();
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
        button.Click += (_, _) => { category = title; RenderItems(); };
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
        saved.Clear();
        saved.AddRange(store!.Entries);
        profiles.ItemsSource = new[] { "本地示例" }.Concat(saved.Select(p => p.Name)).ToArray();
        profiles.SelectedIndex = saved.FindIndex(p => p.Id == selected) + 1;
        UpdateActions();
    }

    private void UpdateActions()
    {
        profiles.IsEnabled = db == null && !busy;
        connect.Content = db == null ? "连接" : "断开";
        connect.IsEnabled = !busy && profiles.SelectedIndex >= 0;
        edit.IsEnabled = remove.IsEnabled = !busy && db == null && Selected != null;
        schemas.IsEnabled = db != null && !busy;
        context.Text = db == null ? "" : $"{db.Profile.Name}  /  {Schema}" + (db.Profile.ReadOnly ? "  ·  只读" : "");
    }

    private async Task EditAsync(Profile? profile)
    {
        if (busy || store == null) return;
        var dialog = new ConnectionDialog(profile);
        if (await dialog.ShowDialog<DbSession?>(this) is not { } connected) return;
        if (db != null && !await DisconnectAsync())
        {
            await connected.DisposeAsync();
            return;
        }
        await ChangeConnectionAsync(connected);
    }

    private async Task RemoveAsync()
    {
        if (db != null || Selected is not { } profile) return;
        if (!await Dialogs.ConfirmAsync(this, "移除连接", $"移除“{profile.Name}”和本地保存的查询？数据库本身将保留。")) return;
        store!.Remove(profile.Id);
        Profiles(Guid.Empty);
    }

    private async Task ChangeConnectionAsync(DbSession? connected)
    {
        if (db != null) { await DisconnectAsync(); return; }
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
                string? password = p.Kind == DbKind.SQLite ? "" :
                    await Dialogs.PromptAsync(this, $"密码  ·  {p.User} @ {p.Host}", "", true);
                if (password == null) return;
                status.Text = $"正在连接 {p.Name}…";
                opening = await DbSession.OpenAsync(p, password, lifetime.Token);
            }
            opening ??= await DbSession.DemoAsync(lifetime.Token);
            var names = await opening.SchemasAsync(lifetime.Token);
            if (closed) return;
            if (connected != null)
            {
                store.Save(connected.Profile);
                Profiles(connected.Profile.Id);
            }
            db = opening;
            switching = true;
            schemas.ItemsSource = names;
            schemas.SelectedIndex = names.Count == 0 || db.Profile.Kind == DbKind.MySql &&
                db.Profile.Database.Length == 0 && names.Count > 1 ? -1 : 0;
            switching = false;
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
                    FROM order_details ORDER BY created_at DESC LIMIT 100;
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
        if (busy || db == null) return false;
        if (NeedsConfirmation() && !await ConfirmCloseAsync()) return false;
        busy = true;
        var old = db;
        db = null;
        revision++;
        foreach (var tab in tabs.Items.OfType<TabItem>()) Stop(tab);
        tabs.Items.Clear();
        schemas.ItemsSource = null;
        items.ItemsSource = null;
        catalog.Clear();
        category = "表";
        search.Text = "";
        status.Text = "已断开。选择其他连接或新建连接。";
        UpdateActions();
        try { await old.DisposeAsync(); }
        finally { busy = false; UpdateActions(); }
        return true;
    }

    private async Task LoadAsync()
    {
        int current = ++revision;
        catalog.Clear();
        items.ItemsSource = null;
        UpdateActions();
        if (db == null || Schema.Length == 0) return;
        status.Text = "正在加载对象…";
        var list = await db.ObjectsAsync(Schema, lifetime.Token);
        if (current != revision || closed) return;
        catalog = list;
        RenderItems();
    }

    private IEnumerable<SavedQuery> Queries(string schema) =>
        store!.Queries.Where(q => q.Connection == db?.Profile.Id && q.Schema == schema);

    private void RenderItems()
    {
        if (db == null || Schema.Length == 0) return;
        string filter = search.Text?.Trim() ?? "";
        bool Fits(string s) => s.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var data = new List<ListBoxItem>();
        void Add(string name, string tip, object target)
        {
            var row = new ListBoxItem
            {
                Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
                Tag = target, Padding = new Thickness(12, 5), FontSize = 13
            };
            ToolTip.SetTip(row, tip == "" ? name : name + "\n" + tip);
            data.Add(row);
        }
        if (category == "查询")
        {
            foreach (var query in Queries(Schema).Where(q => Fits(q.Name))) Add(query.Name, "", query);
        }
        else foreach (var obj in catalog.Where(o => o.IsView == (category == "视图") && (Fits(o.Name) || Fits(o.Comment))))
            Add(obj.Name, obj.Comment, obj);
        items.ItemsSource = data;
        status.Text = $"{db.Profile.Name}   /   {Schema}   /   {category}    ·    {data.Count:N0} 项" +
            (category == "查询" && data.Count == 0 ? "    新建查询后可按 Ctrl+S 保存" : "");
    }

    private void OpenItem()
    {
        if (db == null || items.SelectedItem is not ListBoxItem item) return;
        if (item.Tag is DbObject table) Run(() => OpenTableAsync(table));
        if (item.Tag is SavedQuery query)
        {
            var tab = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Tag is Document d &&
                d.Schema == query.Schema && d.SavedName == query.Name);
            if (tab != null) tabs.SelectedItem = tab;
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
        var title = new TextBlock { Foreground = PageUi.Ink, MaxWidth = 195, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        void UpdateTitle()
        {
            if (tab.Tag is not Document current) return;
            title.Text = (body is QueryPage { Dirty: true } ? "● " : "") + current.Title;
            ToolTip.SetTip(title, $"{current.Schema}  /  {current.Title}");
        }
        if (body is QueryPage query) query.DirtyChanged += UpdateTitle;
        UpdateTitle();
        var close = Action("×", "关闭", () => CloseTabAsync(tab));
        close.Padding = new Thickness(5, 0);
        close.MinHeight = 21;
        close.Background = Brushes.Transparent;
        close.BorderThickness = new Thickness(0);
        tab.Header = Row(title, close);
        tabs.Items.Add(tab);
        tabs.SelectedItem = tab;
        welcome.IsVisible = false;
        return tab;
    }

    private QueryPage AddQuery(string sql, string? name = null, string? savedName = null)
    {
        RequireDatabase();
        var page = new QueryPage(db!, Schema, sql);
        AddTab(new Document(Schema, name ?? $"查询 {++number}", savedName), page);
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
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开 SQL 文件", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SQL") { Patterns = ["*.sql"] }, FilePickerFileTypes.All]
        });
        if (files.Count == 0) return;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        AddQuery(await reader.ReadToEndAsync(), files[0].Name);
    }

    private async Task SaveAsync(bool file)
    {
        if (Active is not { Content: QueryPage query, Tag: Document doc } tab || db == null)
            throw new InvalidOperationException("请先打开查询编辑器。");
        if (file)
        {
            var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存 SQL 文件", DefaultExtension = "sql", SuggestedFileName = Path.GetFileNameWithoutExtension(doc.Title) + ".sql"
            });
            if (destination == null) return;
            await using var output = await destination.OpenWriteAsync();
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(Encoding.UTF8.GetBytes(query.Sql));
            await output.FlushAsync();
            status.Text = $"已导出 {destination.Name}";
            if (doc.SavedName == null) query.Dirty = false;
            return;
        }
        string? name = doc.SavedName ?? (await Dialogs.PromptAsync(this, "保存本地查询", doc.Title))?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (doc.SavedName == null && Queries(doc.Schema).Any(q => q.Name == name))
            throw new InvalidOperationException("同名查询已存在，请选择其他名称。");
        store!.Save(new SavedQuery(db.Profile.Id, doc.Schema, name, query.Sql));
        tab.Tag = doc with { Title = name, SavedName = name };
        query.Dirty = false;
        if (tab.Header is StackPanel header && header.Children[0] is TextBlock title)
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
        var tab = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Tag is Document d &&
            d.Schema == table.Schema && d.Table?.Name == table.Name);
        if (tab != null) { tabs.SelectedItem = tab; return; }
        var page = new TablePage(db, table);
        AddTab(new Document(table.Schema, table.Name, Table: table), page);
        await page.ReloadAsync();
    }

    private async Task ShowTablesAsync()
    {
        RequireDatabase();
        var schema = Schema;
        var tab = tabs.Items.OfType<TabItem>().FirstOrDefault(t =>
            t.Content is DataGrid && t.Tag is Document d && d.Schema == schema);
        if (tab == null)
        {
            var grid = ResultsGrid.Create();
            grid.DoubleTapped += (_, _) =>
            {
                if (grid.SelectedItem is DataRow row)
                    Run(() => OpenTableAsync(new DbObject(schema, $"{row[0]}", false, "")));
            };
            tab = AddTab(new Document(schema, "表 · " + schema), grid);
        }
        else tabs.SelectedItem = tab;
        var source = db!;
        var data = await source.ObjectListAsync(schema, lifetime.Token);
        if (source == db && tabs.Items.Contains(tab)) ResultsGrid.Bind((DataGrid)tab.Content!, data);
    }

    private async Task RefreshAsync()
    {
        RequireDatabase();
        if (Active?.Content is TablePage table) await table.ReloadAsync();
        else if (Active?.Content is DataGrid && Active.Tag is Document doc && doc.Schema == Schema)
            await ShowTablesAsync();
        await LoadAsync();
    }

    private bool NeedsConfirmation() => tabs.Items.OfType<TabItem>().Any(NeedsConfirmation);
    private static bool NeedsConfirmation(TabItem tab) => tab.Content is QueryPage { Dirty: true } or QueryPage { IsRunning: true };
    private Task<bool> ConfirmCloseAsync() => Dialogs.ConfirmAsync(this, "关闭查询",
        "仍有未保存或正在运行的查询。继续将放弃未保存的修改，并请求停止运行中的查询。已执行的修改可能仍然有效。");

    private static void Stop(TabItem tab)
    {
        if (tab.Content is QueryPage q) q.Stop();
        if (tab.Content is TablePage t) t.Stop();
    }

    private async Task CloseTabAsync(TabItem? tab)
    {
        if (tab == null || NeedsConfirmation(tab) && !await ConfirmCloseAsync()) return;
        Stop(tab);
        tabs.Items.Remove(tab);
        welcome.IsVisible = tabs.Items.Count == 0;
    }
}
