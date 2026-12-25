namespace MyDBConsoleLite;

internal sealed class ConnectionDialog : Form
{
    private readonly Profile original;
    private readonly ComboBox kind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox name = new() { PlaceholderText = "例如 本地开发" };
    private readonly ComboBox environment = new() { Width = 160, MaxLength = 16, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button color = new() { Text = "颜色…", AutoSize = true };
    private readonly Label driver = new() { AutoSize = true, ForeColor = PageStyle.Muted, Margin = new Padding(3, 8, 0, 0) };
    private string tint;
    private readonly TextBox host = new();
    private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535 };
    private readonly TextBox user = new();
    private readonly TextBox password = new() { UseSystemPasswordChar = true };
    private readonly TextBox database = new();
    private readonly CheckBox save = new() { Text = "使用 Windows 账户保护并保存密码", AutoSize = true };
    private readonly CheckBox tls = new() { Text = "强制 TLS，验证证书和主机名", AutoSize = true };
    private readonly CheckBox readOnly = new() { Text = "只读模式", AutoSize = true };
    private readonly Label status = new() { Dock = DockStyle.Fill, ForeColor = PageStyle.Muted, AutoEllipsis = true };
    private readonly Button choose = new() { Text = "打开…", AutoSize = true };
    private readonly Button create = new() { Text = "新建…", AutoSize = true };
    private readonly Button test = new() { Text = "测试连接", AutoSize = true };
    private readonly Button connect = new() { Text = "保存并连接", AutoSize = true };
    private readonly TableLayoutPanel fields = new() { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(18, 16, 18, 0) };
    private readonly CancellationTokenSource closing = new();
    private DbKind Kind => (DbKind)kind.SelectedIndex;
    public Entry? Result { get; private set; }
    public DbSession? Session { get; private set; }

    public ConnectionDialog(Entry? entry)
    {
        SuspendLayout();
        original = entry?.Profile ?? new();
        Text = entry == null ? "新建连接" : "编辑连接";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        BackColor = Color.White;
        ForeColor = PageStyle.Ink;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(548, 558);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        kind.Items.AddRange(["MySQL / MariaDB", "PostgreSQL", "SQLite", "SQL Server"]);
        kind.SelectedIndex = (int)original.Kind;
        name.Text = original.Name;
        environment.Items.AddRange(["正式", "测试", "开发"]);
        environment.Text = original.Environment;
        tint = original.EnvironmentColor;
        void RefreshTint()
        {
            color.Enabled = !string.IsNullOrWhiteSpace(environment.Text);
            color.ForeColor = PageStyle.Tint(original with { Environment = environment.Text.Trim(), EnvironmentColor = tint }, PageStyle.Muted);
        }
        environment.TextChanged += (_, _) => { tint = ""; RefreshTint(); };
        color.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = color.ForeColor, FullOpen = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            tint = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            RefreshTint();
        };
        var reset = new Button { Text = "清除", AutoSize = true };
        reset.Click += (_, _) => environment.Text = "";
        foreach (var button in new[] { color, reset, choose, create, test }) PageStyle.StyleButton(button);
        PageStyle.StyleButton(connect, primary: true);
        kind.FlatStyle = environment.FlatStyle = FlatStyle.Flat;
        RefreshTint();
        host.Text = original.Host;
        port.Value = original.Port;
        user.Text = original.User;
        database.Text = original.Database;
        tls.Checked = original.Tls;
        readOnly.Checked = original.ReadOnly;
        save.Checked = original.SavePassword;
        try { password.Text = entry?.Password() ?? ""; }
        catch (System.Security.Cryptography.CryptographicException) { password.PlaceholderText = "无法解密，请重新输入密码"; }

        void Row(string label, Control field)
        {
            int i = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            fields.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, i);
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            fields.Controls.Add(field, 1, i);
        }
        Row("连接名称", name);
        var tag = new FlowLayoutPanel { Height = 36, WrapContents = false };
        tag.Controls.AddRange([environment, color, reset]);
        Row("环境标签", tag);
        Row("数据库类型", kind);
        Row("主机", host);
        Row("端口", port);
        Row("用户名", user);
        Row("密码", password);
        Row("库名 / 文件", database);
        var files = new FlowLayoutPanel { Height = 36, WrapContents = false };
        files.Controls.AddRange([choose, create, driver]);
        Row("", files);
        Row("", save);
        Row("", tls);
        Row("", readOnly);
        fields.Controls.Add(status, 0, fields.RowCount++);
        fields.SetColumnSpan(status, 2);
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(12, 8, 12, 6), BackColor = PageStyle.Light
        };
        PageStyle.StyleButton(cancel);
        actions.Controls.AddRange([cancel, connect, test]);
        Controls.AddRange([fields, actions]);
        AcceptButton = connect;
        CancelButton = cancel;
        FormClosed += (_, _) => closing.Cancel();
        kind.SelectedIndexChanged += (_, _) =>
        {
            port.Value = Kind switch { DbKind.PostgreSql => 5432, DbKind.SqlServer => 1433, _ => 3306 };
            database.Clear();
            newFile = null;
            tls.Checked = true;
            password.Clear();
            Configure();
        };
        host.TextChanged += (_, _) => password.Clear();
        port.ValueChanged += (_, _) => password.Clear();
        choose.Click += (_, _) => Browse(false);
        create.Click += (_, _) => Browse(true);
        connect.Click += async (_, _) => await OpenAsync(false);
        test.Click += async (_, _) => await OpenAsync(true);
        Configure();
        ResumeLayout(true);
    }

    private void Configure()
    {
        bool file = Kind == DbKind.SQLite;
        host.Enabled = port.Enabled = user.Enabled = password.Enabled = tls.Enabled = save.Enabled = !file;
        choose.Visible = create.Visible = file;
        bool server = Kind == DbKind.SqlServer;
        if (server) { tls.Checked = true; tls.Enabled = false; }
        driver.Visible = server;
        driver.Text = "需安装 Microsoft ODBC Driver 18 for SQL Server";
        tls.Text = server ? "验证服务器证书和主机名（连接始终加密）" : "强制 TLS，验证证书和主机名";
        database.ReadOnly = file;
        database.PlaceholderText = file ? "选择数据库文件" :
            server ? "必须填写目标数据库名" :
            Kind == DbKind.PostgreSql ? "默认为 postgres" : "可选，连接后可选择数据库";
        status.Text = server ? "使用 SQL 登录。只读模式仅允许单条 SELECT，建议配合只读账号。" : file ? "新建文件将在保存并连接时创建。" : "未勾选强制 TLS 时，连接可能回退到明文传输。";
    }

    private string? newFile;
    private void Browse(bool fresh)
    {
        using FileDialog dialog = fresh ? new SaveFileDialog { DefaultExt = "sqlite", OverwritePrompt = true }
            : new OpenFileDialog { CheckFileExists = true };
        dialog.Filter = "SQLite 数据库|*.sqlite;*.sqlite3;*.db|所有文件|*.*";
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (fresh && File.Exists(dialog.FileName))
        {
            MessageBox.Show(this, "请选择尚不存在的文件名。已有数据库请使用“打开”。");
            return;
        }
        database.Text = dialog.FileName;
        newFile = fresh ? database.Text : null;
        if (fresh) readOnly.Checked = false;
        if (name.TextLength == 0) name.Text = Path.GetFileNameWithoutExtension(database.Text);
    }

    private async Task OpenAsync(bool testing)
    {
        bool file = Kind == DbKind.SQLite;
        bool fresh = file && newFile == database.Text;
        var profile = original with
        {
            Environment = environment.Text.Trim(), EnvironmentColor = color.Enabled ? tint : "",
            Name = name.Text.Trim(), Kind = Kind, Host = file ? "" : host.Text.Trim(),
            Port = (int)port.Value, User = file ? "" : user.Text.Trim(), Database = database.Text.Trim(),
            ReadOnly = readOnly.Checked, Tls = !file && tls.Checked, SavePassword = !file && save.Checked
        };
        if (!testing && profile.Name.Length == 0) { name.Focus(); status.Text = "请填写连接名称。"; return; }
        if (file ? profile.Database.Length == 0 : profile.Host.Length == 0 || profile.User.Length == 0)
        {
            status.Text = file ? "请选择 SQLite 文件。" : "请填写主机和用户名。";
            return;
        }
        if (Kind == DbKind.SqlServer && profile.Database.Length == 0)
        {
            database.Focus();
            status.Text = "SQL Server 必须填写目标数据库名。";
            return;
        }
        if (fresh && (testing || profile.ReadOnly)) { status.Text = "新文件需要以可写模式保存并连接后才能测试。"; return; }
        fields.Enabled = connect.Enabled = test.Enabled = false;
        status.Text = "正在连接…";
        var ct = closing.Token;
        try
        {
            string secret = file ? "" : password.Text;
            var entry = testing ? null : Entry.Create(profile, secret);
            var db = fresh ? await DbSession.CreateAsync(profile, ct) : await DbSession.OpenAsync(profile, secret, ct);
            if (testing || ct.IsCancellationRequested)
            {
                await db.DisposeAsync();
                if (!ct.IsCancellationRequested) status.Text = "连接成功。";
                return;
            }
            Result = entry;
            Session = db;
            DialogResult = DialogResult.OK;
        }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested)
            {
                status.Text = "连接失败。请检查连接参数。";
                MessageBox.Show(this, error.Message, "无法连接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally { if (!ct.IsCancellationRequested) fields.Enabled = connect.Enabled = test.Enabled = true; }
    }

    public static string? Prompt(IWin32Window owner, string title, string value = "", bool secret = false)
    {
        using var dialog = new Form
        {
            Text = title, ClientSize = new Size(390, 102), StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi
        };
        dialog.SuspendLayout();
        var field = new TextBox { Text = value, UseSystemPasswordChar = secret, Left = 16, Top = 16, Width = 358 };
        var ok = new Button { Text = "确定", Left = 208, Top = 58, AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Left = 297, Top = 58, AutoSize = true, DialogResult = DialogResult.Cancel };
        dialog.BackColor = Color.White;
        PageStyle.StyleButton(ok, primary: true);
        PageStyle.StyleButton(cancel);
        dialog.Controls.AddRange([field, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        dialog.ResumeLayout(true);
        return dialog.ShowDialog(owner) == DialogResult.OK ? field.Text : null;
    }
}
