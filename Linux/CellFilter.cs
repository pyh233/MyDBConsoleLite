using System.Data;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MyDBConsoleLite;

internal sealed partial class TablePage
{
    private void CellContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not DataGrid grid || grid != pane.Grid || mode != Tab.Data || IsRunning) return;
        DataRow? row;
        int index;
        if (e.Source is Control source && source.FindAncestorOfType<DataGridCell>(true) is { } cell)
        {
            if (cell.FindDescendantOfType<TextBlock>()?.Tag is not int column) return;
            row = cell.DataContext as DataRow;
            index = column;
        }
        else
        {
            // Only the keyboard shortcut can fall back to the current selection.
            if (e.TryGetPosition(grid, out _) || grid.CurrentColumn == null) return;
            row = grid.SelectedItem as DataRow;
            index = grid.CurrentColumn.DisplayIndex;
        }
        if (row == null || index < 0 || index >= grid.Columns.Count) return;
        grid.SelectedItem = row;
        grid.CurrentColumn = grid.Columns[index];
        var match = new MenuItem { Header = "追加匹配条件" };
        var exclude = new MenuItem { Header = "追加排除条件" };
        var menu = new ContextMenu { Items = { match, exclude } };
        match.Click += (_, _) => AppendFilter(row, index, false);
        exclude.Click += (_, _) => AppendFilter(row, index, true);
        e.Handled = true;
        menu.Open(grid);
    }

    private void AppendFilter(DataRow row, int index, bool exclude)
    {
        if (mode != Tab.Data || IsRunning || pane.Grid.ItemsSource is not DataRow[] data ||
            data.Length == 0 || data[0].Table != row.Table || row.RowState == DataRowState.Detached) return;
        try
        {
            string condition = CellCondition(db.Profile.Kind, row, index, exclude, filter.Text ?? "", fields);
            filter.Text = condition;
            filter.CaretIndex = condition.Length;
            filter.Focus();
            pane.Summary("已追加条件，按回车应用。");
        }
        catch (ArgumentException error) { pane.Summary(error.Message, PageUi.Red); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            pane.Summary("筛选条件过于复杂，请改用 SQL 查询。", PageUi.Red);
        }
    }

    internal static string CellCondition(DbKind kind, DataRow row, int index, bool exclude, string previous,
        DataTable? fields = null) => CellFilter.Append(kind, row, index, exclude, previous, fields);
}
