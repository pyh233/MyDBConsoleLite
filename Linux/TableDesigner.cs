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
    private string Widths => kind == DbKind.SQLite ? "155,165,50,50,50,50,140,44" : "155,165,50,50,50,50,140,165,44";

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
            _ => ["INTEGER", "TEXT", "REAL", "BLOB", "NUMERIC"]
        };
        Title = (creating ? "新建表" : "设计表") + "  ·  " + schema;
        Width = kind == DbKind.SQLite ? 840 : 1020;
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
            var field = new DesignField { Type = kind == DbKind.SQLite ? "TEXT" : "VARCHAR(255)", Nullable = true };
            design.Fields.Add(field);
            var input = AddRow(field);
            input.Focus();
            scroller.ScrollToEnd();
        };
        var controls = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 14) };
        controls.Children.Add(kind == DbKind.SQLite
            ? PageUi.Columns("Auto,*,Auto", PageUi.Label("表名"), name, add)
            : PageUi.Columns("Auto,*,Auto,*,Auto", PageUi.Label("表名"), name, PageUi.Label("注释"), comment, add));
        if (kind == DbKind.MySql) controls.Children.Add(Options());

        string[] headers = kind == DbKind.SQLite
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
        ComboBox Picker(string[] values, string chosen)
        {
            var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            Fill(picker, values, chosen);
            return picker;
        }
        static void Fill(ComboBox picker, string[] values, string chosen)
        {
            var options = new[] { "默认" }.Concat(values.Where(v => v.Length > 0)).ToList();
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
            design.Collation = "";
            Fill(collation, design.Collations(design.Charset), "");
            collation.IsEnabled = design.Charset != "";
        };
        return PageUi.Columns("Auto,*,Auto,*,Auto,1.65*", PageUi.Label("引擎"), engine, PageUi.Label("字符集"),
            charset, PageUi.Label("排序规则"), collation);
    }

    private TextBox AddRow(DesignField field)
    {
        bool existing = field.OriginalName != null;
        bool fixedType = existing && kind == DbKind.SQLite || field.Generated;
        var fieldName = new TextBox { Text = field.Name, IsReadOnly = field.Generated, Watermark = "字段名" };
        var type = new AutoCompleteBox
        {
            Text = field.Type, ItemsSource = types, MinimumPrefixLength = 0,
            IsEnabled = !fixedType, Watermark = "可输入自定义类型"
        };
        ToolTip.SetTip(type, "输入类型与长度，或按向下键选择类型");
        var primary = Flag(field.Primary, creating && !existing);
        var nullable = Flag(field.Nullable, !fixedType && !field.Primary);
        var auto = Flag(field.Auto, creating && !existing);
        var unique = Flag(field.Unique, !existing && (creating || kind != DbKind.SQLite));
        ToolTip.SetTip(unique, "仅用于新增字段。已有约束请在索引页查看。");
        var text = new TextBox { Text = field.Comment, IsReadOnly = field.Generated };
        var value = new TextBox { Text = field.DefaultValue, IsReadOnly = existing, Watermark = "未设置" };
        var drop = PageUi.Button("−", existing ? "生成删除此字段的 SQL" : "移除字段", PageUi.Red);
        drop.IsEnabled = !field.Generated && !(existing && field.Primary);
        Control[] cells = kind == DbKind.SQLite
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
        text.TextChanging += (_, _) => field.Comment = text.Text ?? "";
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
