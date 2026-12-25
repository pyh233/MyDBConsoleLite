using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace MyDBConsoleLite;

internal sealed partial class ResultsPane
{
    internal readonly Button Find = PageUi.Button("查找", "在本页结果中查找，不重跑 SQL  Ctrl+F");
    internal readonly Border FindBar = new() { IsVisible = false };
    private TextBox? findInput;

    private void CloseFind()
    {
        FindBar.IsVisible = false;
        FindBar.Child = null;
        findInput = null;
    }

    internal void OpenFind()
    {
        if (!Find.IsEnabled || Content != Grid) return;
        if (findInput != null)
        {
            findInput.Focus();
            findInput.SelectAll();
            return;
        }

        var input = findInput = new TextBox { Watermark = "查找当前页，回车定位", MaxLength = 1024, MinWidth = 120 };
        var previous = PageUi.Button("↑", "上一个匹配项  Shift+Enter");
        var next = PageUi.Button("↓", "下一个匹配项  Enter");
        var close = PageUi.Button("×", "关闭查找  Esc");
        var position = PageUi.Label("仅查找本页");
        int cursor = -1;
        void End() { CloseFind(); Grid.Focus(); }
        void Move(bool backwards)
        {
            if (input.Text is not { Length: > 0 } term || Grid.ItemsSource is not DataRow[] rows) return;
            cursor = FindCell(rows, term, cursor, backwards);
            if (cursor < 0) { position.Text = "本页未找到"; return; }
            int column = cursor % Grid.Columns.Count;
            int row = cursor / Grid.Columns.Count;
            Grid.SelectedItem = rows[row];
            Grid.CurrentColumn = Grid.Columns[column];
            Grid.ScrollIntoView(rows[row], Grid.CurrentColumn);
            long offset = Grid.Tag is int n ? n : 0;
            position.Text = $"第 {offset + row + 1:N0} 行 · {rows[row].Table.Columns[column].Caption}";
            input.Focus();
        }

        input.TextChanging += (_, _) => { cursor = -1; position.Text = "仅查找本页"; };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) End();
            else if (e.Key is Key.Enter or Key.F3) Move(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            else return;
            e.Handled = true;
        };
        previous.Click += (_, _) => Move(true);
        next.Click += (_, _) => Move(false);
        close.Click += (_, _) => End();
        FindBar.Child = PageUi.Columns("1.5*,Auto,Auto,*,Auto", input, previous, next, position, close);
        FindBar.Padding = new Thickness(9, 4);
        FindBar.IsVisible = true;
        input.Focus();
    }

    // Walk the existing grid rows once, without copying the payload or collecting matches.
    internal static int FindCell(DataRow[] rows, string term, int start, bool backwards)
    {
        if (rows.Length == 0 || term.Length == 0) return -1;
        int width = rows[0].Table.Columns.Count;
        int count = rows.Length * width;
        int index = start;
        for (int i = 0; i < count; i++)
        {
            index += backwards ? -1 : 1;
            if (index < 0) index = count - 1;
            if (index >= count) index = 0;
            object cell = rows[index / width][index % width];
            string? text = cell is DBNull ? "NULL" : cell.ToString();
            if (text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) return index;
        }
        return -1;
    }
}
