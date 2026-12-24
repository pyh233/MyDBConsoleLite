using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace MyDBConsoleLite;

internal sealed partial class MainWindow
{
    // Structure changes always open an editable preview. Running it uses normal SQL confirmation.
    private QueryPage? Preview(DbSession source, string schema, string title, string sql)
    {
        if (closed || db != source || Schema != schema || source.Profile.ReadOnly) return null;
        var page = AddQuery(sql, title, allowEmptySchema: true);
        page.Dirty = true;
        page.Executed += () => { if (source == db && Schema == schema) Run(LoadAsync); };
        return page;
    }

    private async Task CreateSchemaAsync()
    {
        if (db is not { Profile.ReadOnly: false } source || source.Profile.Kind == DbKind.SQLite) return;
        var kind = source.Profile.Kind;
        bool mysql = kind == DbKind.MySql;
        string title = mysql ? "新建数据库" : "新建模式";
        string schema = Schema;
        string? name = (await Dialogs.PromptAsync(this, title, ""))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        string id = Transfer.Identifier(kind, name);
        var page = Preview(source, schema, title, mysql
            ? $"CREATE DATABASE {id} CHARACTER SET utf8mb4;" : $"CREATE SCHEMA {id};");
        if (page == null) return;
        page.Executed += () => Run(async () =>
        {
            var names = await source.SchemasAsync(lifetime.Token);
            if (db != source || closed) return;
            string selected = Schema;
            switching = true;
            schemas.ItemsSource = names;
            schemas.SelectedItem = names.Contains(name) && selected == schema ? name : selected;
            switching = false;
            await LoadAsync();
        });
    }

    private ContextMenu TableMenu(DbSession source, DbObject table)
    {
        MenuItem Item(string label, Func<Task> command)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => { if (db == source && Schema == table.Schema) Run(command); };
            return item;
        }
        return new ContextMenu
        {
            Items =
            {
                Item("设计表", () => DesignAsync(table)),
                Item("创建索引…", () => CreateIndexAsync(source, table)),
                Item("重命名表…", async () =>
                {
                    string? name = (await Dialogs.PromptAsync(this, "重命名表", table.Name))?.Trim();
                    if (string.IsNullOrEmpty(name) || name == table.Name) return;
                    string target = source.Profile.Kind == DbKind.MySql
                        ? source.Qualified(table with { Name = name }) : Transfer.Identifier(source.Profile.Kind, name);
                    Preview(source, table.Schema, "重命名表", $"ALTER TABLE {source.Qualified(table)} RENAME TO {target};");
                }),
                Item("生成删除表语句", () =>
                {
                    Preview(source, table.Schema, "删除表", $"DROP TABLE {source.Qualified(table)};");
                    return Task.CompletedTask;
                })
            }
        };
    }

    private async Task CreateIndexAsync(DbSession source, DbObject table)
    {
        var columns = await source.FieldsAsync(table, lifetime.Token);
        if (closed || db != source || Schema != table.Schema) return;
        var field = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = columns.Select(f => f.Name).ToArray(), SelectedIndex = 0
        };
        var name = new TextBox { Watermark = "默认按表名和字段名生成" };
        var unique = new CheckBox { Content = "唯一索引" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var confirm = PageUi.Button("生成 SQL", "在查询中预览创建索引语句", PageUi.Blue);
        var dialog = new Window
        {
            Title = $"创建索引  ·  {table.Name}", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = 430, ShowInTaskbar = false, CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 12,
                Children =
                {
                    PageUi.Columns("60,*", PageUi.Label("索引名"), name),
                    PageUi.Columns("60,*", PageUi.Label("字段"), field),
                    PageUi.Columns("*,Auto,Auto", unique, cancel, confirm)
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this) || field.SelectedItem is not string column) return;
        var kind = source.Profile.Kind;
        string Id(string value) => Transfer.Identifier(kind, value);
        string index = string.IsNullOrWhiteSpace(name.Text) ? $"idx_{table.Name}_{column}" : name.Text.Trim();
        string target = kind == DbKind.SQLite ? Id(table.Name) : source.Qualified(table);
        string qualifier = unique.IsChecked == true ? "UNIQUE " : "";
        Preview(source, table.Schema, "创建索引", $"CREATE {qualifier}INDEX {Id(index)} ON {target} ({Id(column)});");
    }
}
