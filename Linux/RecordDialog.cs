using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MyDBConsoleLite;

internal enum RowAction { Create, Edit, Duplicate, Delete, Import }

internal sealed class RecordDialog : Window
{
    private readonly Dictionary<string, Func<(bool Write, string? Value)>> entries = new();

    public RecordDialog(string table, RowAction action, List<DesignField> fields, DataRow? source)
    {
        bool editing = action == RowAction.Edit;
        Title = (editing ? "编辑记录" : action == RowAction.Duplicate ? "复制记录" : "新增记录") + "  ·  " + table;
        Width = 720;
        Height = 520;
        MinWidth = 530;
        MinHeight = 285;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var rows = new StackPanel { Spacing = 8 };
        int rowIndex = source?.Table.Rows.IndexOf(source) ?? -1;
        bool cannotDuplicate = false;
        foreach (var field in fields)
        {
            bool supplied = source != null && source.Table.Columns.Contains(field.Name);
            string? original = supplied ? source![field.Name] as string : null;
            // SQLite may mix real blobs and text that looks like hex in the same column.
            bool binary = original != null && (editing || !field.Primary && !field.Auto) &&
                DbSession.BinaryCell(source!.Table.Columns[field.Name]!, rowIndex);
            if (binary && action == RowAction.Duplicate && !field.Generated) cannotDuplicate = true;
            bool locked = binary || field.Generated || editing && (field.Primary || field.Auto);
            bool prefill = supplied && !editing && !field.Primary && !field.Auto && !locked;
            var title = PageUi.Label(field.Name + (field.Primary ? "  ◆" : ""));
            title.Foreground = PageUi.Ink;
            title.FontWeight = FontWeight.SemiBold;
            var label = new StackPanel { Children = { title, PageUi.Label(binary ? "二进制 · 只读" : field.Type) } };
            ToolTip.SetTip(label, $"{field.Name}  {field.Type}\n{field.Comment}".Trim());
            var input = new TextBox
            {
                Text = editing || prefill ? original ?? "" : "",
                Watermark = editing && original == null ? "NULL" : "", IsReadOnly = locked,
                AcceptsReturn = true, MaxHeight = 110, TextWrapping = TextWrapping.Wrap
            };
            var mode = PageUi.Picker(112, editing ? "不修改" : "用默认值", "输入值", "NULL");
            mode.SelectedIndex = prefill ? original == null ? 2 : 1 : 0;
            mode.IsEnabled = !locked;
            input.IsEnabled = mode.SelectedIndex != 2;
            input.TextChanging += (_, _) => { if (!locked) mode.SelectedIndex = 1; };
            mode.SelectionChanged += (_, _) => input.IsEnabled = mode.SelectedIndex != 2;
            if (!locked)
                entries.Add(field.Name, () => (mode.SelectedIndex > 0, mode.SelectedIndex == 2 ? null : input.Text ?? ""));
            rows.Children.Add(PageUi.Columns("170,*,Auto", label, input, mode));
        }

        var hint = PageUi.Label(editing ? "只提交改动的字段。主键及自动生成的字段只读。" :
            "留在「用默认值」的字段不会写入。选择「输入值」后留空可写入空字符串。");
        hint.Margin = new Thickness(0, 0, 0, 14);
        var submit = new Button { Content = editing ? "保存修改" : "插入记录" };
        if (cannotDuplicate)
        {
            submit.IsEnabled = false;
            hint.Foreground = PageUi.Red;
            hint.Text = "此行含二进制数据，不能直接复制。请使用 SQL 编辑器。";
        }
        submit.Classes.Add("accent");
        var cancel = new Button { Content = "取消", IsCancel = true };
        cancel.Click += (_, _) => Close();
        submit.Click += (_, _) =>
        {
            var values = new Dictionary<string, string?>();
            foreach (var (name, read) in entries)
            {
                var entry = read();
                if (entry.Write) values.Add(name, entry.Value);
            }
            if (values.Count == 0)
            {
                hint.Foreground = PageUi.Red;
                hint.Text = "请至少填写一个字段，或选择 NULL。";
                return;
            }
            Close(values);
        };
        var footer = PageUi.Columns("*,Auto,Auto", PageUi.Label("确认后将直接写入数据库"), cancel, submit);
        footer.Margin = new Thickness(0, 14, 0, 0);
        var layout = PageUi.Rows("Auto,*,Auto", hint, new ScrollViewer { Content = rows }, footer);
        layout.Margin = new Thickness(20);
        Content = layout;
    }
}
