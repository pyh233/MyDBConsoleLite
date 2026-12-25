namespace MyDBConsoleLite;

internal sealed class TableDesigner : Form
{
    private readonly Designer design;
    private readonly DbKind kind;
    private readonly bool creating;
    private readonly DataGridView grid = GridTools.Create();
    private readonly ToolStripTextBox name = new() { AutoSize = false, Width = 205 };
    private readonly ToolStripTextBox comment = new() { AutoSize = false, Width = 230 };
    private readonly ToolStripComboBox engine = PageStyle.Picker(132);
    private readonly ToolStripComboBox charset = PageStyle.Picker(130);
    private readonly ToolStripComboBox collation = PageStyle.Picker(245);
    public string Sql { get; private set; } = "";

    public TableDesigner(Designer design, DbKind kind, string schema, bool creating)
    {
        this.design = design;
        this.kind = kind;
        this.creating = creating;
        Text = (creating ? "新建表" : "设计表") + "  ·  " + schema;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(760, 380);
        ClientSize = new Size(920, 545);
        name.Text = design.Name;
        name.ReadOnly = !creating;
        comment.Text = design.Comment;

        var add = PageStyle.Button("＋ 添加字段", "在末尾添加字段", PageStyle.Green);
        var remove = PageStyle.Button("移除字段", "移除当前字段，已有字段将生成 DROP COLUMN", PageStyle.Red);
        add.Click += (_, _) =>
        {
            var row = Add(new DesignField { Type = kind switch { DbKind.SQLite => "TEXT", DbKind.SqlServer => "NVARCHAR(255)", _ => "VARCHAR(255)" } });
            grid.CurrentCell = row.Cells["Name"];
            grid.BeginEdit(true);
        };
        remove.Click += (_, _) =>
        {
            if (grid.CurrentRow is not { Tag: DesignField field } row) return;
            if (field.OriginalName != null)
            {
                if (field.Primary) { MessageBox.Show(this, "删除主键请使用 SQL 编辑器。"); return; }
                if (MessageBox.Show(this, $"移除「{field.OriginalName}」后，运行生成的 SQL 会删除这一列的数据。是否继续？",
                    "移除字段", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes) return;
            }
            grid.Rows.Remove(row);
        };
        var bar = PageStyle.Bar(new ToolStripLabel("表名"), name);
        if (kind is DbKind.PostgreSql or DbKind.MySql) bar.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("表注释"), comment });
        bar.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), add, remove });

        string fallback = creating ? "默认" : "保持当前";
        void Fill(ToolStripComboBox box, string[] options)
        {
            box.Items.Clear();
            box.Items.Add(fallback);
            box.Items.AddRange(options);
            box.SelectedIndex = 0;
        }
        Fill(engine, design.Engines);
        Fill(charset, design.Charsets);
        Fill(collation, []);
        collation.Enabled = false;
        charset.SelectedIndexChanged += (_, _) =>
        {
            collation.Enabled = charset.SelectedIndex > 0;
            Fill(collation, design.Collations(Value(charset)));
            collation.Items[0] = collation.Enabled && Value(charset) != design.Charset ? "字符集默认" : fallback;
        };
        void Restore(ToolStripComboBox box, string value)
        {
            if (value.Length > 0 && box.Items.Contains(value)) box.SelectedItem = value;
        }
        Restore(engine, design.Engine);
        Restore(charset, design.Charset);
        Restore(collation, design.Collation);
        var options = PageStyle.Bar();
        if (kind == DbKind.MySql)
            options.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("存储引擎"), engine,
                new ToolStripLabel("默认字符集"), charset, new ToolStripLabel("排序规则"), collation });
        else if (creating && kind is DbKind.PostgreSql or DbKind.SQLite)
        {
            bool sqlite = kind == DbKind.SQLite;
            string hint = sqlite ? "仅允许 INT、INTEGER、REAL、TEXT、BLOB、ANY 类型" :
                "异常停机后会清空表数据，不复制到备用服务器，仅用于可重建的数据";
            var option = PageStyle.Button(sqlite ? "严格类型 STRICT" : "不记录日志 UNLOGGED", hint, PageStyle.Blue);
            option.CheckOnClick = true;
            option.CheckedChanged += (_, _) =>
            {
                option.ForeColor = option.Checked ? Color.White : PageStyle.Blue;
                if (sqlite) design.Strict = option.Checked;
                else design.Unlogged = option.Checked;
            };
            options.Items.AddRange(new ToolStripItem[] { option, new PageStyle.InfoLabel { Text = hint, ForeColor = PageStyle.Muted } });
        }
        else options.Visible = false;
        var generate = PageStyle.Button("生成 SQL →", "在查询页预览，确认后再运行", PageStyle.Blue);
        generate.Alignment = ToolStripItemAlignment.Right;
        generate.Click += (_, _) => Generate();
        var cancel = PageStyle.Button("取消", "放弃更改", PageStyle.Muted);
        cancel.Alignment = ToolStripItemAlignment.Right;
        cancel.Click += (_, _) => Close();
        var footer = PageStyle.Bar(generate, cancel, new PageStyle.InfoLabel
        {
            Text = kind == DbKind.MySql && !creating
                ? "字符集和排序规则只更改表默认值，已有列不会自动转换。预览后请手动运行。"
                : "默认值直接输入文本，留空表示未设置。生成后请在查询页检查并手动运行。",
            ForeColor = PageStyle.Muted
        });
        footer.Dock = DockStyle.Bottom;

        grid.ReadOnly = false;
        grid.AllowUserToOrderColumns = false;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 32;
        grid.ColumnHeadersHeight = 32;
        grid.DefaultCellStyle.NullValue = "";
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.Columns.Add("Name", "字段名");
        grid.Columns["Name"]!.Width = 180;
        grid.Columns.Add("Type", "数据类型");
        grid.Columns["Type"]!.Width = 168;
        foreach (var (id, label) in new[] { ("Primary", "主键"), ("Nullable", "可空"), ("Auto", "自增"), ("Unique", "唯一") })
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = id, HeaderText = label, Width = 62 });
        grid.Columns.Add("Default", "默认值");
        grid.Columns["Default"]!.Width = 148;
        grid.Columns.Add("Comment", "注释");
        grid.Columns["Comment"]!.MinimumWidth = 150;
        grid.Columns["Comment"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns["Comment"]!.Visible = kind is DbKind.MySql or DbKind.PostgreSql;
        foreach (DataGridViewColumn col in grid.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        foreach (var field in design.Fields) Add(field);
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var row = grid.Rows[e.RowIndex];
            if (row.Tag is not DesignField { OriginalName: null }) return;
            if (e.ColumnIndex == grid.Columns["Auto"]!.Index && row.Cells["Auto"].Value is true)
                row.Cells["Primary"].Value = true;
            if (e.ColumnIndex != grid.Columns["Primary"]!.Index) return;
            bool primary = row.Cells["Primary"].Value is true;
            if (primary) row.Cells["Nullable"].Value = false;
            else row.Cells["Auto"].Value = false;
            row.Cells["Nullable"].ReadOnly = primary;
        };
        grid.EditingControlShowing += (_, e) =>
        {
            if (e.Control is not TextBox box) return;
            box.AutoCompleteMode = AutoCompleteMode.None;
            if (grid.CurrentCell?.OwningColumn?.Name != "Type") return;
            string[] choices = kind switch
            {
                DbKind.SQLite when design.Strict => ["INTEGER", "REAL", "TEXT", "BLOB", "ANY", "INT"],
                DbKind.SQLite => ["INTEGER", "REAL", "TEXT", "NUMERIC", "BLOB"],
                DbKind.SqlServer => ["BIGINT", "INT", "SMALLINT", "BIT", "NVARCHAR(255)", "NVARCHAR(MAX)", "VARCHAR(255)", "DECIMAL(10,2)", "DATETIME2(3)", "DATE", "UNIQUEIDENTIFIER"],
                DbKind.PostgreSql => ["BIGINT", "INTEGER", "VARCHAR(255)", "NUMERIC(10,2)", "TEXT", "BOOLEAN", "TIMESTAMP", "DATE", "JSONB", "UUID"],
                _ => ["BIGINT", "INT", "SMALLINT", "TINYINT", "VARCHAR(255)", "CHAR(32)", "TEXT", "DECIMAL(10,2)", "DATE", "DATETIME(3)", "TIMESTAMP", "JSON"]
            };
            var list = new AutoCompleteStringCollection();
            list.AddRange(choices);
            box.AutoCompleteSource = AutoCompleteSource.CustomSource;
            box.AutoCompleteCustomSource = list;
            box.AutoCompleteMode = AutoCompleteMode.Suggest;
        };
        Controls.AddRange([grid, footer, options, bar]);
        if (creating) Shown += (_, _) => name.Focus();
    }

    private static string Value(ToolStripComboBox box) => box.SelectedIndex > 0 ? box.Text : "";

    private DataGridViewRow Add(DesignField field)
    {
        var row = grid.Rows[grid.Rows.Add(field.Name, field.Type, field.Primary, field.Nullable, field.Auto, field.Unique,
            field.DefaultValue ?? "", field.Comment)];
        row.Tag = field;
        bool original = field.OriginalName != null;
        row.Cells["Primary"].ReadOnly = row.Cells["Auto"].ReadOnly = !creating;
        row.Cells["Default"].ReadOnly = original;
        row.Cells["Unique"].ReadOnly = original || !creating && kind == DbKind.SQLite;
        row.Cells["Type"].ReadOnly = original && kind == DbKind.SQLite;
        row.Cells["Nullable"].ReadOnly = field.Primary || original && kind == DbKind.SQLite;
        if (kind == DbKind.SqlServer && original) row.Cells["Name"].ReadOnly = true;
        if (field.Generated || kind == DbKind.SqlServer && original && field.Auto) row.ReadOnly = true;
        foreach (DataGridViewCell cell in row.Cells)
            if (cell.ReadOnly) cell.Style.ForeColor = PageStyle.Muted;
        return row;
    }

    private void Generate()
    {
        try
        {
            if (!grid.EndEdit()) return;
            design.Name = name.Text;
            design.Comment = comment.Text;
            design.Engine = Value(engine);
            design.Charset = Value(charset);
            design.Collation = Value(collation);
            design.Fields.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var field = (DesignField)row.Tag!;
                var c = row.Cells;
                field.Name = $"{c["Name"].Value}";
                field.Type = $"{c["Type"].Value}";
                field.Primary = c["Primary"].Value is true;
                field.Nullable = c["Nullable"].Value is true;
                field.Auto = c["Auto"].Value is true;
                field.Unique = c["Unique"].Value is true;
                if (field.OriginalName == null) field.DefaultValue = c["Default"].Value is string { Length: > 0 } s ? s : null;
                field.Comment = $"{c["Comment"].Value}";
                design.Fields.Add(field);
            }
            Sql = design.Preview();
            DialogResult = DialogResult.OK;
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "检查表结构", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
