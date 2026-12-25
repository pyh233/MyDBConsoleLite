using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace MyDBConsoleLite;

internal sealed class TableDesigner : Window
{
    private readonly Designer design;
    private readonly DbKind kind;
    private readonly bool creating;
    private readonly StackPanel rows = new() { Spacing = 6 };
    private readonly ScrollViewer scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox name;
    private readonly TextBox comment;
    private readonly TextBlock feedback = PageUi.Label();
    private readonly string[] types;
    private static readonly string[] StrictTypes = ["INTEGER", "TEXT", "REAL", "BLOB", "INT", "ANY"];
    private bool HasComments => kind is DbKind.MySql or DbKind.PostgreSql;
    private string Widths => HasComments ? "155,165,50,50,50,50,140,165,44" : "155,165,50,50,50,50,140,44";

    public TableDesigner(Designer design, DbKind kind, string schema, bool creating)
    {
        this.design = design;
        this.kind = kind;
        this.creating = creating;
        types = kind switch
        {
            DbKind.MySql => ["BIGINT", "INT", "TINYINT", "DECIMAL(10,2)", "DOUBLE", "VARCHAR(255)", "CHAR(32)",
                "TEXT", "LONGTEXT", "DATETIME(3)", "TIMESTAMP", "DATE", "TIME", "BLOB", "JSON"],
            DbKind.PostgreSql => ["BIGINT", "INTEGER", "SMALLINT", "NUMERIC(10,2)", "REAL", "BOOLEAN",
                "VARCHAR(255)", "TEXT", "TIMESTAMP", "TIMESTAMPTZ", "DATE", "BYTEA", "JSONB", "UUID"],
            DbKind.SqlServer => ["BIGINT", "INT", "SMALLINT", "BIT", "DECIMAL(18,2)", "FLOAT",
                "NVARCHAR(255)", "NVARCHAR(MAX)", "VARCHAR(255)", "DATE", "DATETIME2(3)", "UNIQUEIDENTIFIER", "VARBINARY(MAX)"],
            _ => ["INTEGER", "TEXT", "REAL", "BLOB", "NUMERIC"]
        };
        Title = (creating ? "新建表" : "设计表") + "  ·  " + schema;
        Width = HasComments ? 1020 : 840;
        Height = 580;
        MinWidth = 620;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        name = new TextBox { Text = design.Name, IsReadOnly = !creating, Watermark = "输入表名" };
        comment = new TextBox { Text = design.Comment, Watermark = "表注释" };
        var add = PageUi.Button("＋ 添加字段", "在末尾添加字段", PageUi.Green);
        add.Click += (_, _) =>
        {
            var field = new DesignField
            {
                Type = kind switch { DbKind.SQLite => "TEXT", DbKind.SqlServer => "NVARCHAR(255)", _ => "VARCHAR(255)" },
                Nullable = true
            };
            design.Fields.Add(field);
            var input = AddRow(field);
            input.Focus();
            scroller.ScrollToEnd();
        };
        var controls = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 14) };
        controls.Children.Add(!HasComments
            ? PageUi.Columns("Auto,*,Auto", PageUi.Label("表名"), name, add)
            : PageUi.Columns("Auto,*,Auto,*,Auto", PageUi.Label("表名"), name, PageUi.Label("注释"), comment, add));
        if (kind == DbKind.MySql) controls.Children.Add(Options());
        if (creating && kind == DbKind.PostgreSql)
        {
            var unlogged = new CheckBox { Content = "UNLOGGED  不记录预写日志", IsChecked = design.Unlogged };
            unlogged.IsCheckedChanged += (_, _) => design.Unlogged = unlogged.IsChecked == true;
            controls.Children.Add(PageUi.Columns("Auto,*", unlogged,
                PageUi.Label("仅用于可重建的数据。异常停机后会清空，数据不会复制到备用服务器。")));
        }
        if (creating && kind == DbKind.SQLite)
        {
            var strict = new CheckBox { Content = "STRICT  严格类型", IsChecked = design.Strict };
            strict.IsCheckedChanged += (_, _) =>
            {
                design.Strict = strict.IsChecked == true;
                foreach (var type in rows.Children.OfType<Grid>().SelectMany(r => r.Children.OfType<AutoCompleteBox>()))
                {
                    string? previous = type.Text;
                    type.ItemsSource = design.Strict ? StrictTypes : types;
                    type.Text = previous;
                }
            };
            controls.Children.Add(PageUi.Columns("Auto,*", strict,
                PageUi.Label("仅允许 INTEGER、INT、TEXT、REAL、BLOB、ANY。")));
        }
        if (!creating && kind == DbKind.MySql)
            controls.Children.Add(PageUi.Label("默认字符集和排序规则用于新字段，已有字段保留原定义。更改引擎可能重建表。"));

        string[] headers = !HasComments
            ? ["字段名", "类型", "主键", "可空", "自增", "唯一", "默认值", ""]
            : ["字段名", "类型", "主键", "可空", "自增", "唯一", "默认值", "注释", ""];
        var header = PageUi.Columns(Widths, headers.Select(PageUi.Label).ToArray());
        header.Background = PageUi.Light;
        header.Height = 30;
        rows.Children.Add(header);
        foreach (var field in design.Fields) AddRow(field);
        scroller.Content = rows;

        var cancel = new Button { Content = "取消", IsCancel = true };
        var generate = PageUi.Button("生成 SQL", "在新的查询页查看生成的 SQL");
        generate.Classes.Add("accent");
        cancel.Click += (_, _) => Close();
        generate.Click += (_, _) => Generate();
        feedback.Text = "生成后在查询页检查并手动执行 SQL。空白默认值表示未设置。";
        var footer = PageUi.Columns("*,Auto,Auto", feedback, cancel, generate);
        footer.Margin = new Thickness(0, 14, 0, 0);
        var layout = PageUi.Rows("Auto,*,Auto", controls, scroller, footer);
        layout.Margin = new Thickness(20);
        Content = layout;
        if (creating) Opened += (_, _) => name.Focus();
    }

    private Grid Options()
    {
        string originalCharset = design.Charset;
        string originalCollation = design.Collation;
        ComboBox Picker(string[] values, string chosen)
        {
            var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            Fill(picker, values, chosen);
            return picker;
        }
        void Fill(ComboBox picker, string[] values, string chosen, bool reset = false)
        {
            var options = new[] { creating || reset ? "默认" : "保持原值" }.Concat(values.Where(v => v.Length > 0)).ToList();
            if (chosen.Length > 0 && !options.Contains(chosen)) options.Add(chosen);
            picker.ItemsSource = options;
            picker.SelectedIndex = chosen.Length == 0 ? 0 : options.IndexOf(chosen);
        }
        static string Choice(ComboBox box) => box.SelectedIndex > 0 ? (string)box.SelectedItem! : "";

        var engine = Picker(design.Engines, design.Engine);
        var charset = Picker(design.Charsets, design.Charset);
        var collation = Picker(design.Collations(design.Charset), design.Collation);
        collation.IsEnabled = design.Charset != "";
        ToolTip.SetTip(collation, "请先选择字符集，再选择匹配的排序规则。");
        engine.SelectionChanged += (_, _) => design.Engine = Choice(engine);
        collation.SelectionChanged += (_, _) => design.Collation = Choice(collation);
        charset.SelectionChanged += (_, _) =>
        {
            design.Charset = Choice(charset);
            bool changed = originalCharset != design.Charset;
            design.Collation = changed ? "" : originalCollation;
            Fill(collation, design.Collations(design.Charset), design.Collation, changed && design.Charset.Length > 0);
            collation.IsEnabled = design.Charset != "";
        };
        return PageUi.Columns("Auto,*,Auto,*,Auto,1.65*", PageUi.Label("引擎"), engine, PageUi.Label("默认字符集"),
            charset, PageUi.Label("默认排序规则"), collation);
    }

    private TextBox AddRow(DesignField field)
    {
        bool existing = field.OriginalName != null;
        bool fixedType = field.Generated || existing && (kind == DbKind.SQLite || kind == DbKind.SqlServer && field.Auto);
        var fieldName = new TextBox
        {
            Text = field.Name, IsReadOnly = field.Generated || existing && kind == DbKind.SqlServer, Watermark = "字段名"
        };
        var type = new AutoCompleteBox
        {
            Text = field.Type, ItemsSource = design.Strict ? StrictTypes : types, MinimumPrefixLength = 0,
            IsEnabled = !fixedType, Watermark = "可输入自定义类型"
        };
        ToolTip.SetTip(type, "输入类型与长度，或按向下键选择类型");
        var primary = Flag(field.Primary, creating && !existing);
        var nullable = Flag(field.Nullable, !fixedType && !field.Primary);
        var auto = Flag(field.Auto, creating && !existing);
        var unique = Flag(field.Unique, !existing && (creating || kind != DbKind.SQLite));
        ToolTip.SetTip(unique, "仅用于新增字段。已有约束请在索引页查看。");
        var text = HasComments ? new TextBox { Text = field.Comment, IsReadOnly = field.Generated } : null;
        var value = new TextBox { Text = field.DefaultValue, IsReadOnly = existing, Watermark = "未设置" };
        var drop = PageUi.Button("−", existing ? "生成删除此字段的 SQL" : "移除字段", PageUi.Red);
        drop.IsEnabled = !field.Generated && !(existing && field.Primary);
        Control[] cells = text == null
            ? [fieldName, type, primary, nullable, auto, unique, value, drop]
            : [fieldName, type, primary, nullable, auto, unique, value, text, drop];
        var row = PageUi.Columns(Widths, cells);
        rows.Children.Add(row);

        fieldName.TextChanging += (_, _) => field.Name = fieldName.Text ?? "";
        type.TextChanged += (_, _) => field.Type = type.Text ?? "";
        primary.IsCheckedChanged += (_, _) =>
        {
            field.Primary = primary.IsChecked == true;
            if (field.Primary) nullable.IsChecked = false;
            else auto.IsChecked = false;
            nullable.IsEnabled = !fixedType && !field.Primary;
        };
        nullable.IsCheckedChanged += (_, _) => field.Nullable = nullable.IsChecked == true;
        unique.IsCheckedChanged += (_, _) => field.Unique = unique.IsChecked == true;
        auto.IsCheckedChanged += (_, _) =>
        {
            field.Auto = auto.IsChecked == true;
            if (field.Auto) primary.IsChecked = true;
        };
        if (text != null) text.TextChanging += (_, _) => field.Comment = text.Text ?? "";
        value.TextChanging += (_, _) => field.DefaultValue = string.IsNullOrEmpty(value.Text) ? null : value.Text;
        drop.Click += async (_, _) =>
        {
            if (existing && !await Dialogs.ConfirmAsync(this, "删除字段",
                    $"将从设计中移除 {field.OriginalName}。执行生成的 SQL 会删除该字段的数据，继续吗？")) return;
            design.Fields.Remove(field);
            rows.Children.Remove(row);
        };
        return fieldName;
    }

    private static CheckBox Flag(bool value, bool editable) => new()
    {
        IsChecked = value, IsEnabled = editable, HorizontalAlignment = HorizontalAlignment.Center
    };

    private void Generate()
    {
        if (creating) design.Name = name.Text?.Trim() ?? "";
        design.Comment = comment.Text ?? "";
        try
        {
            string sql = design.Preview();
            if (string.IsNullOrWhiteSpace(sql)) feedback.Text = "未检测到变更。";
            else Close(sql);
        }
        catch (Exception error)
        {
            feedback.Foreground = PageUi.Red;
            feedback.Text = error.Message;
            ToolTip.SetTip(feedback, error.Message);
        }
    }
}
