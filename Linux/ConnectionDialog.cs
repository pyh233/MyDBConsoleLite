using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace MyDBConsoleLite;

internal static class ProfileLabels
{
    internal static readonly Dictionary<string, string> Colors = new()
    {
        ["自动"] = "", ["红色"] = "#B42335", ["橙色"] = "#A4520B", ["绿色"] = "#087450",
        ["蓝色"] = "#165EBA", ["紫色"] = "#7450B2", ["青色"] = "#06747B"
    };

    internal static bool Valid(string color) => color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);

    internal static IBrush Color(string? environment, string? value)
    {
        if (value != null && Valid(value)) return Brush.Parse(value);
        return Brush.Parse(Colors[environment?.Trim() switch
        {
            "正式" or "生产" => "红色", "测试" or "预发" => "橙色", "开发" => "绿色", _ => "蓝色"
        }]);
    }

    internal static string Name(Profile p) =>
        string.IsNullOrWhiteSpace(p.Environment) ? p.Name : $"[{p.Environment}] {p.Name}";

    internal static string Location(Profile profile, string schema)
    {
        string database = profile.Kind == DbKind.SqlServer ? $"  /  {profile.Database}" : "";
        return $"{Name(profile)}{database}  /  {schema}" + (profile.ReadOnly ? "  ·  只读" : "");
    }

    internal static void Set(TextBlock target, Profile? profile, string text)
    {
        target.Inlines?.Clear();
        target.Text = "";
        if (!string.IsNullOrWhiteSpace(profile?.Environment))
        {
            target.Inlines!.Add(new Run("● ") { Foreground = Color(profile.Environment, profile.EnvironmentColor) });
            target.Inlines.Add(new Run(text));
        }
        else target.Text = text;
        ToolTip.SetTip(target, text);
    }
}

internal sealed class ConnectionDialog : Window
{
    private readonly Profile original;
    private readonly CancellationTokenSource closing = new();
    private readonly StackPanel fields = new() { Spacing = 10 };
    private readonly StackPanel network = new() { Spacing = 10 };
    private readonly StackPanel sqlite = new() { Spacing = 10 };
    private readonly TextBox name = new() { Watermark = "例如 本地开发" };
    private readonly AutoCompleteBox environment = new()
    {
        ItemsSource = new[] { "正式", "测试", "开发" }, Watermark = "例如 正式、测试、开发", MinimumPrefixLength = 0
    };
    private readonly AutoCompleteBox color = new()
    {
        ItemsSource = ProfileLabels.Colors.Keys, Watermark = "自动", MinimumPrefixLength = 0
    };
    private readonly ComboBox kind = new()
    {
        ItemsSource = new[] { "MySQL / MariaDB", "PostgreSQL", "SQLite", "SQL Server" },
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TextBox host = new();
    private readonly TextBox port = new() { MaxLength = 5 };
    private readonly TextBox user = new();
    private readonly TextBox password = new() { PasswordChar = '●', IsUndoEnabled = false, Watermark = "仅本次使用" };
    private readonly CheckBox remember = new() { Content = "保存密码到系统密钥环" };
    private string? pendingSecret;

    internal string? TakeSecret() => Interlocked.Exchange(ref pendingSecret, null);
    private readonly TextBox database = new();
    private readonly CheckBox tls = new() { Content = "强制 TLS，验证服务器证书和主机名" };
    private readonly CheckBox readOnly = new() { Content = "只读模式" };
    private readonly TextBox filePath = new() { Watermark = "请选择或输入数据库文件的绝对路径" };
    private readonly CheckBox create = new() { Content = "新建 SQLite 文件" };
    private readonly Button browse = new();
    private readonly Button test = new() { Content = "测试连接" };
    private readonly Button connect = new() { Content = "保存并连接", IsDefault = true };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray };

    private DbKind Kind => (DbKind)kind.SelectedIndex;
    private bool NewFile => Kind == DbKind.SQLite && create.IsChecked == true;

    public ConnectionDialog(Profile? existing = null)
    {
        original = existing ?? new Profile();
        Title = existing == null ? "新建连接" : "编辑连接";
        Width = 510;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        name.Text = original.Name;
        kind.SelectedIndex = (int)original.Kind;
        host.Text = Kind == DbKind.SQLite ? "localhost" : original.Host;
        port.Text = original.Port.ToString();
        user.Text = original.User;
        if (Kind == DbKind.SQLite) filePath.Text = original.Database;
        else database.Text = original.Database;
        tls.IsChecked = original.Tls;
        remember.IsEnabled = SecretStore.Available;
        remember.IsChecked = original.SavePassword && remember.IsEnabled;
        ToolTip.SetTip(remember, "需要系统 Secret Service 和 /usr/bin/secret-tool。未勾选时仅本次使用密码。");
        readOnly.IsChecked = original.ReadOnly;

        fields.Children.Add(Row("连接名称", name));
        environment.Text = original.Environment;
        color.Text = ProfileLabels.Colors.FirstOrDefault(p => p.Value == original.EnvironmentColor).Key
            ?? original.EnvironmentColor;
        ToolTip.SetTip(environment, "输入环境名称或按向下键选择预设，留空隐藏标记。最多 20 个字符。");
        ToolTip.SetTip(color, "按向下键选择颜色，也可以输入 #RRGGBB 色值。默认按环境名称匹配。");
        var marker = new TextBlock { Text = "●", FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        void Preview() => marker.Foreground = ProfileLabels.Color(environment.Text, SelectedColor());
        environment.TextChanged += (_, _) => Preview();
        color.TextChanged += (_, _) => Preview();
        Preview();
        var label = new Grid { ColumnDefinitions = new("*,Auto,112"), ColumnSpacing = 8 };
        Grid.SetColumn(marker, 1);
        Grid.SetColumn(color, 2);
        label.Children.Add(environment);
        label.Children.Add(marker);
        label.Children.Add(color);
        fields.Children.Add(Row("环境标记", label));
        fields.Children.Add(Row("数据库类型", kind));
        var address = new Grid { ColumnDefinitions = new("*,Auto,86"), ColumnSpacing = 10 };
        var portLabel = new TextBlock { Text = "端口", VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(portLabel, 1);
        Grid.SetColumn(port, 2);
        address.Children.Add(host);
        address.Children.Add(portLabel);
        address.Children.Add(port);
        network.Children.Add(Row("主机", address));
        network.Children.Add(Row("用户名", user));
        network.Children.Add(Row("密码", password));
        network.Children.Add(Row("", remember));
        network.Children.Add(Row("数据库", database));
        network.Children.Add(Row("", tls));
        var files = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(browse, 1);
        files.Children.Add(filePath);
        files.Children.Add(browse);
        sqlite.Children.Add(Row("文件路径", files));
        sqlite.Children.Add(Row("", create));
        fields.Children.Add(network);
        fields.Children.Add(sqlite);
        fields.Children.Add(Row("", readOnly));
        ToolTip.SetTip(readOnly, "可减少误写风险。需要严格限制写入时，请使用只读数据库账户。");

        var cancel = new Button { Content = "取消", IsCancel = true };
        connect.Classes.Add("accent");
        var actions = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(connect, 3);
        actions.Children.Add(test);
        actions.Children.Add(cancel);
        actions.Children.Add(connect);
        Content = new StackPanel
        {
            Margin = new Thickness(22), Spacing = 16,
            Children = { fields, status, actions }
        };

        kind.SelectionChanged += (_, _) =>
        {
            port.Text = Kind switch { DbKind.PostgreSql => "5432", DbKind.SqlServer => "1433", _ => "3306" };
            database.Text = password.Text = "";
            tls.IsChecked = true;
            Configure();
        };
        host.TextChanging += (_, _) => password.Text = "";
        port.TextChanging += (_, _) => password.Text = "";
        user.TextChanging += (_, _) => password.Text = "";
        create.IsCheckedChanged += (_, _) =>
        {
            filePath.Text = "";
            if (NewFile) readOnly.IsChecked = false;
            Configure();
        };
        tls.IsCheckedChanged += (_, _) => { password.Text = ""; Configure(); };
        remember.IsCheckedChanged += (_, _) => Hint();
        foreach (var field in new[] { host, port, user, password, database, filePath })
            field.TextChanging += (_, _) => Hint();
        readOnly.IsCheckedChanged += (_, _) => Hint();
        browse.Click += async (_, _) => await BrowseAsync();
        test.Click += async (_, _) => await OpenAsync(true);
        connect.Click += async (_, _) => await OpenAsync(false);
        cancel.Click += (_, _) => Close();
        Opened += (_, _) =>
        {
            if (existing != null && Kind != DbKind.SQLite) password.Focus();
            else name.Focus();
        };
        Closed += (_, _) =>
        {
            closing.Cancel();
            password.Text = "";
            closing.Dispose();
        };
        Configure();
    }

    private string SelectedColor()
    {
        string value = color.Text?.Trim() ?? "";
        return ProfileLabels.Colors.GetValueOrDefault(value, value);
    }

    private static Grid Row(string title, Control input)
    {
        var row = new Grid { ColumnDefinitions = new("88,*") };
        row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        return row;
    }

    private void Configure()
    {
        sqlite.IsVisible = Kind == DbKind.SQLite;
        network.IsVisible = !sqlite.IsVisible;
        browse.Content = NewFile ? "新建…" : "打开…";
        database.Watermark = Kind switch
        {
            DbKind.PostgreSql => "默认为 postgres", DbKind.SqlServer => "必填，输入目标数据库名称",
            _ => "可选，连接后可选择数据库"
        };
        tls.IsEnabled = Kind != DbKind.SqlServer;
        if (Kind == DbKind.SqlServer) tls.IsChecked = true;
        readOnly.IsEnabled = test.IsEnabled = !NewFile;
        Hint();
    }

    private void Hint()
    {
        password.Watermark = remember.IsChecked == true
            ? original.SavePassword ? "连接地址等设置未变时可留空使用已存密码" : "连接成功后保存"
            : "仅本次使用";
        status.Text = Kind == DbKind.SQLite
            ? NewFile ? "保存并连接时才会创建文件，已有文件不会被覆盖。" : "请选择已有的 SQLite 数据库文件。"
            : Kind == DbKind.SqlServer
                ? "需安装 unixODBC 和 Microsoft ODBC Driver 18 for SQL Server。"
                    + (readOnly.IsChecked == true ? "请同时使用只读账号。" : "")
            : tls.IsChecked != true ? "未强制 TLS，连接可能回退到明文传输。"
            : !remember.IsEnabled ? "未检测到 secret-tool，密码仅本次使用。"
            : remember.IsChecked == true ? "测试连接不会保存密码。请点「保存并连接」。"
            : "密码不会保存，下次连接时需要重新输入。";
    }

    private async Task BrowseAsync()
    {
        var ct = closing.Token;
        bool fresh = NewFile;
        var filter = new FilePickerFileType("SQLite 数据库") { Patterns = ["*.sqlite", "*.sqlite3", "*.db"] };
        try
        {
            using var picked = fresh
                ? await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "新建 SQLite 数据库", SuggestedFileName = "database.sqlite",
                    DefaultExtension = "sqlite", FileTypeChoices = [filter], ShowOverwritePrompt = false
                })
                : (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "打开 SQLite 数据库", AllowMultiple = false,
                    FileTypeFilter = [filter, new FilePickerFileType("所有文件") { Patterns = ["*"] }]
                })).FirstOrDefault();
            if (ct.IsCancellationRequested || picked == null || NewFile != fresh) return;
            string? path = picked.TryGetLocalPath();
            if (path == null) { status.Text = "请选择本地文件。"; return; }
            if (fresh && File.Exists(path)) { status.Text = "文件已存在，请另选文件名。"; return; }
            filePath.Text = path;
            if (string.IsNullOrWhiteSpace(name.Text)) name.Text = Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) await Dialogs.AlertAsync(this, "无法选择文件", e.Message);
        }
    }

    private async Task OpenAsync(bool testing)
    {
        if (!fields.IsEnabled) return;
        bool file = Kind == DbKind.SQLite;
        bool fresh = NewFile;
        string label = environment.Text?.Trim() ?? "";
        string tint = SelectedColor();
        if (label.Length > 20 || label.Any(char.IsControl))
        {
            environment.Focus();
            status.Text = "请将环境名称限制在 20 个字符以内，并去掉换行等控制字符。";
            return;
        }
        if (tint.Length > 0 && !ProfileLabels.Valid(tint))
        {
            color.Focus();
            status.Text = "请从下拉列表选择颜色，或输入 #RRGGBB 格式的色值。";
            return;
        }
        int number = 3306;
        if (!file && (!int.TryParse(port.Text, out number) || number is < 1 or > 65535))
        {
            port.Focus();
            status.Text = "端口必须是 1 到 65535 之间的整数。";
            return;
        }
        var profile = original with
        {
            Kind = Kind, Name = name.Text?.Trim() ?? "", Host = file ? "" : host.Text?.Trim() ?? "",
            Environment = label, EnvironmentColor = tint,
            Port = number, User = file ? "" : user.Text?.Trim() ?? "",
            Database = file ? filePath.Text ?? "" : database.Text?.Trim() ?? "",
            Tls = Kind == DbKind.SqlServer || !file && tls.IsChecked == true, SavePassword = !file && remember.IsChecked == true,
            ReadOnly = !fresh && readOnly.IsChecked == true
        };
        if (!testing && profile.Name.Length == 0) { name.Focus(); status.Text = "请填写连接名称。"; return; }
        if (Kind == DbKind.SqlServer && profile.Database.Length == 0)
        {
            database.Focus();
            status.Text = "请填写 SQL Server 的目标数据库名称。";
            return;
        }
        if (file && !Path.IsPathFullyQualified(profile.Database))
        {
            filePath.Focus();
            status.Text = "请选择或输入完整的 SQLite 文件路径。";
            return;
        }
        if (!file && (profile.Host.Length == 0 || profile.User.Length == 0))
        {
            status.Text = "请填写主机和用户名。";
            return;
        }
        if (fresh && testing) return;

        string secret = file ? "" : password.Text ?? "";
        var ct = closing.Token;
        fields.IsEnabled = test.IsEnabled = connect.IsEnabled = false;
        status.Text = "正在连接…";
        try
        {
            if (profile.SavePassword && original.SavePassword && secret.Length == 0 &&
                SecretStore.Key(original) == SecretStore.Key(profile))
            {
                var saved = await SecretStore.LookupAsync(original, ct);
                if (saved == null)
                {
                    status.Text = "无法读取密钥环，请重新输入密码或取消保存。";
                    return;
                }
                secret = saved;
            }
            var db = fresh ? await DbSession.CreateAsync(profile, ct) : await DbSession.OpenAsync(profile, secret, ct);
            if (testing || ct.IsCancellationRequested)
            {
                await db.DisposeAsync();
                if (!ct.IsCancellationRequested) status.Text = "连接成功。";
                return;
            }
            if (profile.SavePassword) pendingSecret = secret;
            Close(db);
        }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            status.Text = "连接失败，请检查连接参数。";
            string message = secret.Length > 0 ? e.Message.Replace(secret, "••••") : e.Message;
            await Dialogs.AlertAsync(this, "无法连接", message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                fields.IsEnabled = connect.IsEnabled = true;
                test.IsEnabled = !NewFile;
            }
        }
    }
}
