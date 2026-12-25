using System.Data;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace MyDBConsoleLite;

internal static class PageUi
{
    internal static readonly IBrush Blue = Brush.Parse("#155FCD");
    internal static readonly IBrush Green = Brush.Parse("#0B794D");
    internal static readonly IBrush Red = Brush.Parse("#B93746");
    internal static readonly IBrush Ink = Brush.Parse("#23344B");
    internal static readonly IBrush Muted = Brush.Parse("#64748A");
    internal static readonly IBrush Light = Brush.Parse("#F5F8FC");
    internal static readonly IBrush Line = Brush.Parse("#DFE6EF");

    internal static Button Button(string text, string tip, IBrush? color = null)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(9, 4), MinHeight = 29,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 13
        };
        if (color != null) button.Foreground = color;
        ToolTip.SetTip(button, tip);
        return button;
    }

    private static readonly IBrush Selected = Brush.Parse("#DDEBFF");

    internal static void Flat(Button button)
    {
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.CornerRadius = new CornerRadius(5);
        button.Padding = new Thickness(7, 4);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        if (!button.IsSet(Avalonia.Controls.Button.ForegroundProperty)) button.Foreground = Ink;
    }

    internal static void Select(Button button, bool selected)
    {
        button.Background = selected ? Selected : Brushes.Transparent;
        button.Foreground = selected ? Blue : Ink;
        button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
    }

    internal static ComboBox StylePicker(ComboBox picker)
    {
        picker.Background = Brushes.White;
        picker.BorderBrush = Line;
        picker.CornerRadius = new CornerRadius(5);
        picker.MinHeight = 29;
        picker.FontSize = 13;
        return picker;
    }

    internal static ComboBox Picker(int width, params string[] options) => StylePicker(new ComboBox
    {
        ItemsSource = options, SelectedIndex = options.Length > 0 ? 0 : -1,
        Width = width, VerticalAlignment = VerticalAlignment.Center
    });

    internal static TextBlock Label(string text = "") => new()
    {
        Text = text, FontSize = 13, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0)
    };

    internal static Border Strip(Control content) => new()
    {
        Background = Light, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1),
        Padding = new Thickness(9, 5), Child = content
    };

    internal static Border Bar(TextBlock status, params Control[] controls)
    {
        var actions = new WrapPanel { ItemSpacing = 4, LineSpacing = 3 };
        foreach (var item in controls)
        {
            if (item is Button button && !button.Classes.Contains("accent")) Flat(button);
            actions.Children.Add(item);
        }
        actions.Children.Add(status);
        return Strip(actions);
    }

    internal static Grid Rows(string heights, params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(heights), Background = Brushes.White };
        for (int i = 0; i < controls.Length; i++)
        {
            Grid.SetRow(controls[i], i);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }

    internal static Grid Columns(string widths, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 8 };
        for (int i = 0; i < controls.Length; i++)
        {
            Grid.SetColumn(controls[i], i);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }
}

internal static class FileOutput
{
    // Never truncate a previous export before formatting and flushing the new one.
    internal static async Task WriteAsync(IStorageFile file, Action<Stream> write)
    {
        string? path = file.TryGetLocalPath();
        if (path != null && File.Exists(path))
        {
            path = File.ResolveLinkTarget(path, true)?.FullName ?? path;
            if (new FileInfo(path).IsReadOnly) throw new UnauthorizedAccessException("目标文件为只读，请另选文件。");
        }
        string folder = path == null ? Path.GetTempPath() : Path.GetDirectoryName(path)!;
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        bool replace = File.Exists(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temp, options))
            {
                created = true;
                await Task.Run(() => { write(stream); stream.Flush(true); });
                if (path == null)
                {
                    // A virtual storage provider may expose streams only.
                    stream.Position = 0;
                    await using var output = await file.OpenWriteAsync();
                    if (output.CanSeek) output.SetLength(0);
                    await stream.CopyToAsync(output);
                    return;
                }
            }
            File.Move(temp, path, replace);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}

internal static class ResultsGrid
{
    private static readonly IBrush Stripe = Brush.Parse("#F8FAFD");
    private static readonly IBrush Hover = Brush.Parse("#EDF5FF");
    private static readonly IBrush Selected = Brush.Parse("#DCEBFF");
    private static readonly IBrush SelectedHover = Brush.Parse("#CDE3FF");

    private sealed class ResultColumn(int width) : DataGridTemplateColumn
    {
        internal readonly int ContentWidth = width;
        internal int AssignedWidth = width;
    }

    public static DataGrid Create()
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserResizeColumns = true,
            CanUserReorderColumns = false, CanUserSortColumns = false, RowHeight = 30,
            HeadersVisibility = DataGridHeadersVisibility.All, RowHeaderWidth = 54,
            HorizontalGridLinesBrush = PageUi.Line, VerticalGridLinesBrush = PageUi.Line,
            GridLinesVisibility = DataGridGridLinesVisibility.All, Background = Brushes.White,
            BorderThickness = new Thickness(0), Foreground = PageUi.Ink, FontSize = 13
        };
        // Keep the Fluent theme's selection overlay visible above recycled, striped rows.
        grid.Resources["DataGridGridLinesBrush"] = PageUi.Line;
        grid.Resources["DataGridColumnHeaderBackgroundBrush"] = PageUi.Light;
        grid.Resources["DataGridCellFocusVisualPrimaryBrush"] = PageUi.Blue;
        grid.Resources["DataGridRowHoveredBackgroundColor"] = Hover;
        foreach (var state in new[] { "", "Unfocused", "Hovered", "HoveredUnfocused" })
        {
            grid.Resources[$"DataGridRowSelected{state}BackgroundBrush"] = state.StartsWith("Hovered", StringComparison.Ordinal) ? SelectedHover : Selected;
            grid.Resources[$"DataGridRowSelected{state}BackgroundOpacity"] = 1d;
        }
        grid.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width != e.NewSize.Width) FitColumns(grid);
        };
        grid.LoadingRow += (_, e) =>
        {
            long offset = grid.Tag is int value ? value : 0;
            e.Row.Background = (e.Row.Index & 1) == 0 ? Brushes.White : Stripe;
            e.Row.Foreground = PageUi.Muted;
            e.Row.Header = (offset + e.Row.Index + 1).ToString();
        };
        grid.AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers != KeyModifiers.Control || grid.SelectedItems.Count == 0) return;
            e.Handled = true;
            if (TopLevel.GetTopLevel(grid) is not Window window || window.Clipboard is not { } clipboard) return;
            try
            {
                var rows = grid.SelectedItems.OfType<DataRow>();
                await clipboard.SetTextAsync(string.Join("\n", rows.Select(row =>
                    string.Join("\t", row.ItemArray.Select(v => v?.ToString())))));
            }
            catch (Exception error) { await Dialogs.AlertAsync(window, "复制失败", error.Message); }
        }, RoutingStrategies.Tunnel);
        return grid;
    }

    public static void Bind(DataGrid grid, DataTable data) => Bind(grid, data, null, 0);

    internal static void Bind(DataGrid grid, DataTable data, DataTable? fields, int offset)
    {
        grid.ItemsSource = null;
        grid.Columns.Clear();
        grid.Tag = offset;
        grid.RowHeaderWidth = Math.Max(54, Width(((long)offset + data.Rows.Count).ToString()) + 20);
        var metadata = new Dictionary<string, (string Type, string Comment)>(StringComparer.Ordinal);
        if (fields is { Columns.Count: >= 3 })
            foreach (DataRow row in fields.Rows)
                metadata[$"{row[0]}"] = ($"{row[1]}", $"{row[2]}");

        bool detailed = false;
        bool page = data.ExtendedProperties["Source"] is DbObject;
        foreach (DataColumn field in data.Columns)
        {
            int index = field.Ordinal;
            object? cellIndex = page ? index : null;
            string type = field.ExtendedProperties["Type"] as string ?? "";
            string comment = "";
            if (metadata.TryGetValue(field.ColumnName, out var detail))
            {
                if (detail.Type.Length > 0) type = detail.Type;
                comment = detail.Comment;
            }
            var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            var title = PageUi.Label(field.Caption);
            title.Margin = default;
            title.FontWeight = FontWeight.SemiBold;
            title.Foreground = PageUi.Ink;
            header.Children.Add(title);
            if (type.Length > 0)
            {
                detailed = true;
                var info = PageUi.Label(type);
                info.Margin = default;
                info.Foreground = PageUi.Muted;
                info.FontSize = 12;
                header.Children.Add(info);
            }
            ToolTip.SetTip(header, string.Join("\n", new[] { field.Caption, type, comment }.Where(s => s.Length > 0)));
            // The Fluent header reserves space for its sort indicator even on read-only results.
            int width = Math.Max(Width(field.Caption), Width(type)) + 52;
            for (int i = 0; i < Math.Min(20, data.Rows.Count); i++)
                width = Math.Max(width, Width($"{data.Rows[i][index]}") + 26);
            bool numeric = type.Split('(', ' ', '[')[0].ToUpperInvariant() is
                "INT" or "INT2" or "INT4" or "INT8" or "INT16" or "INT32" or "INT64" or "INTEGER" or
                "BIGINT" or "TINYINT" or "SMALLINT" or "MEDIUMINT" or "FLOAT" or "FLOAT4" or "FLOAT8" or
                "DECIMAL" or "REAL" or "MONEY" or "NUMERIC" or "DOUBLE" or "NUMBER" or "SERIAL" or "BIGSERIAL";
            width = Math.Clamp(width, 94, 350);
            grid.Columns.Add(new ResultColumn(width)
            {
                Header = header, Width = new DataGridLength(width),
                CellTemplate = new FuncDataTemplate<DataRow>((row, _) =>
                {
                    object value = row[index];
                    bool missing = value is DBNull;
                    string text = missing ? "NULL" : $"{value}";
                    var cell = PageUi.Label(text.Length > 512 ? text[..512] + "…" : text);
                    if (cellIndex != null) cell.Tag = cellIndex;
                    cell.Margin = new Thickness(12, 0);
                    cell.TextAlignment = numeric && !missing ? TextAlignment.Right : TextAlignment.Left;
                    cell.Foreground = missing ? PageUi.Muted : PageUi.Ink;
                    if (text.Length > 18) ToolTip.SetTip(cell, cell.Text);
                    return cell;
                })
            });
        }
        grid.ColumnHeaderHeight = detailed ? 51 : 35;
        FitColumns(grid);
        grid.ItemsSource = data.Rows.Cast<DataRow>().ToArray();
    }

    private static void FitColumns(DataGrid grid)
    {
        if (grid.Columns.Count == 0 || grid.Bounds.Width <= 0) return;
        double spare = grid.Bounds.Width - grid.RowHeaderWidth;
        bool expanded = grid.Columns[0] is ResultColumn first && first.AssignedWidth > first.ContentWidth;
        foreach (var column in grid.Columns)
        {
            // A user resized a column. Leave their layout intact until the next result.
            if (column is not ResultColumn c || c.Width.Value != c.AssignedWidth) return;
            spare -= c.ContentWidth;
            if (spare <= 0 && !expanded) return;
        }
        int extra = (int)Math.Clamp(spare / grid.Columns.Count, 0, 72);
        foreach (ResultColumn c in grid.Columns)
        {
            if (c.AssignedWidth == c.ContentWidth + extra) continue;
            c.AssignedWidth = c.ContentWidth + extra;
            c.Width = new DataGridLength(c.AssignedWidth);
        }
    }

    private static int Width(string text)
    {
        int width = 0;
        foreach (char ch in text)
        {
            width += ch > 255 ? 14 : 8;
            if (width >= 350) break;
        }
        return width;
    }

    internal static async Task ExportAsync(Window owner, DataTable data, DbKind kind, DbObject? table, DataTable? fields, string format)
    {
        if (kind == DbKind.SqlServer && format == "SQL")
            throw new NotSupportedException("SQL Server 结果可导出为 CSV 或 JSON。");
        if (data.ExtendedProperties["Omitted"] is true)
            throw new InvalidOperationException("当前结果中有省略的字段，请减少每页记录数后再导出。");
        bool csv = format.StartsWith("CSV", StringComparison.Ordinal);
        var extension = csv ? "csv" : format.ToLowerInvariant();
        string fileName = (table?.Name ?? "查询结果").Replace('/', '_') + "." + extension;
        using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"导出当前结果为 {format}", SuggestedFileName = fileName,
            DefaultExtension = extension, ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType($"{format} 文件") { Patterns = ["*." + extension] }]
        });
        if (file == null) return;
        await FileOutput.WriteAsync(file, stream =>
        {
            if (format == "JSON") Transfer.WriteJson(stream, data);
            else if (format == "SQL") Transfer.WriteSql(stream, data, kind, table, fields);
            else Transfer.WriteCsv(stream, data, spreadsheet: format == "CSV 表格");
        });
    }

    internal static void WriteCsv(Stream stream, DataTable data) => Transfer.WriteCsv(stream, data);
}

internal sealed partial class ResultsPane : ContentControl
{
    internal DataGrid Grid { get; private set; } = ResultsGrid.Create();
    private DbObject? target;
    private DataTable? columns;
    private readonly SelectableTextBlock text = new() { Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer note;
    private DataTable? displayed;
    internal long ResultBytes => ResultMemory.Estimate(displayed);
    internal bool IsExporting { get; private set; }
    internal readonly Button Export = PageUi.Button("导出", "仅导出当前结果集或当前页已显示的记录", PageUi.Blue);
    internal readonly ComboBox Format;
    internal readonly TextBlock Status = PageUi.Label();

    internal ResultsPane(DbKind kind)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        note = new ScrollViewer { Content = text };
        Format = PageUi.Picker(118, kind == DbKind.SqlServer
            ? ["CSV 表格", "CSV 数据库", "JSON"] : ["CSV 表格", "CSV 数据库", "JSON", "SQL"]);
        Find.IsEnabled = Export.IsEnabled = Format.IsEnabled = false;
        Find.Click += (_, _) => OpenFind();
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && Find.IsEnabled)
            {
                e.Handled = true;
                OpenFind();
            }
        }, RoutingStrategies.Tunnel);
        ToolTip.SetTip(Format, "CSV 表格会处理可能被识别为公式的内容。CSV 数据库保留原值，适合再导入。" +
            (kind == DbKind.SqlServer ? "" : "\nSQL 导出为 INSERT 语句，自定义查询的目标表为 exported_data。"));
        Export.Click += async (_, _) =>
        {
            if (IsExporting || displayed == null || TopLevel.GetTopLevel(this) is not Window owner) return;
            IsExporting = true;
            Export.IsEnabled = false;
            try { await ResultsGrid.ExportAsync(owner, displayed, kind, target, columns, (string)Format.SelectedItem!); }
            catch (Exception error) { if (owner.IsVisible) await Dialogs.AlertAsync(owner, "导出失败", error.Message); }
            finally
            {
                IsExporting = false;
                Export.IsEnabled = displayed is { Columns.Count: > 0 };
            }
        };
    }

    internal void Summary(string value, IBrush? brush = null)
    {
        Status.Text = value;
        Status.Foreground = brush ?? PageUi.Muted;
        ToolTip.SetTip(Status, value);
    }

    internal void Message(string message, string summary, bool error = false)
    {
        displayed = null;
        columns = null;
        target = null;
        Grid.ItemsSource = null;
        Grid.Columns.Clear();
        CloseFind();
        Find.IsEnabled = Export.IsEnabled = Format.IsEnabled = false;
        text.Text = message;
        text.Foreground = error ? PageUi.Red : PageUi.Muted;
        Content = note;
        Summary(summary, text.Foreground);
    }

    internal void ReleaseGrid()
    {
        var previous = displayed;
        Message("已释放后台缓存。点击「刷新」按原来的页码和筛选条件重新读取。", "已释放缓存");
        // A detached DataGrid can keep recycled rows alive even after clearing ItemsSource.
        Grid = ResultsGrid.Create();
        previous?.Clear();
    }

    internal void Display(DataTable data, DataTable? fields = null, int offset = 0, DbObject? table = null)
    {
        CloseFind();
        ResultsGrid.Bind(Grid, data, fields, offset);
        displayed = data;
        target = table;
        columns = fields;
        Find.IsEnabled = data.Rows.Count > 0;
        Export.IsEnabled = Format.IsEnabled = data.Columns.Count > 0;
        Content = Grid;
    }
}

internal sealed class QueryPage : UserControl
{
    private static readonly int[] Limits = [500, 1000, 5000, 10000];
    private readonly DbSession db;
    private readonly string schema;
    private readonly TextEditor editor;
    private readonly Button run = PageUi.Button("运行", "运行选中的 SQL 或全文  Ctrl+Enter");
    private readonly Button stop = PageUi.Button("停止", "取消查询  Esc", PageUi.Red);
    private readonly ComboBox limit = PageUi.Picker(110, Limits.Select(n => $"{n:N0} 行").ToArray());
    private readonly ComboBox selector = PageUi.Picker(124);
    private readonly StackPanel resultLabel = new()
    {
        Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
        Children = { ToolbarIcon.Table.Make(), new TextBlock { Text = "查询结果", Foreground = PageUi.Ink,
            FontWeight = FontWeight.SemiBold, FontSize = 13 } }
    };
    private readonly ResultsPane pane;
    private readonly Button explain = PageUi.Button("执行计划", "查看 SELECT 或 WITH 的执行计划");
    private List<DbResult> results = [];
    private CancellationTokenSource? job;
    private string duration = "";
    private bool dirty;

    public string Sql { get => editor.Text; set => editor.Text = value; }
    public bool Dirty
    {
        get => dirty;
        set
        {
            if (dirty == value) return;
            dirty = value;
            DirtyChanged?.Invoke();
        }
    }
    public event Action? DirtyChanged;
    public event Action? Executed;
    public event Action? ResultsLoaded;
    internal long ResultBytes => results.Sum(result => ResultMemory.Estimate(result.Data));
    public event Action<string>? HistoryRequested;
    public bool IsRunning => job != null;

    public QueryPage(DbSession db, string schema, string sql)
    {
        this.db = db;
        this.schema = schema;
        pane = new ResultsPane(db.Profile.Kind);
        editor = SqlEditor.Create(db.Profile.Kind);
        editor.Text = sql;
        editor.TextChanged += (_, _) => Dirty = true;
        editor.TextArea.SelectionChanged += (_, _) => run.Content = editor.SelectionLength > 0 ? "运行选中" : "运行";
        Loaded += (_, _) => editor.TextArea.Focus();
        limit.SelectedIndex = 1;
        ToolTip.SetTip(limit, "每个结果集最多显示的记录数");
        selector.SelectionChanged += (_, _) => DisplayResult();
        ToolbarIcon.Run.Attach(run);
        run.Classes.Add("accent");
        run.Resources["AccentButtonBackground"] = PageUi.Green;
        run.Resources["AccentButtonBackgroundPointerOver"] = Brush.Parse("#09683F");
        run.Resources["AccentButtonBackgroundPressed"] = Brush.Parse("#085634");
        run.Foreground = Brushes.White;
        run.Padding = new Thickness(12, 4);
        ToolbarIcon.Stop.Attach(stop);
        run.Click += async (_, _) => await RunAsync();
        stop.Click += (_, _) => Stop();
        stop.IsEnabled = false;
        var format = PageUi.Button("格式化", "格式化选中的 SQL 或全文  Ctrl+Shift+F");
        format.IsVisible = explain.IsVisible = db.Profile.Kind != DbKind.SqlServer;
        format.Click += (_, _) => FormatSql();
        explain.Click += async (_, _) => await RunAsync(true);
        var history = PageUi.Button("历史", "查看本次连接中当前库的执行历史");
        history.Click += async (_, _) => await HistoryAsync();
        ToolbarIcon.History.Attach(history);
        ToolbarIcon.Format.Attach(format);
        ToolbarIcon.Plan.Attach(explain);
        ToolbarIcon.Find.Attach(pane.Find);
        ToolbarIcon.Export.Attach(pane.Export);
        var resultTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { pane.Find, pane.Format, pane.Export } };
        var resultBar = PageUi.Columns("Auto,*,Auto", new Grid { Children = { resultLabel, selector } },
            pane.Status, resultTools);
        resultBar.RowDefinitions = new RowDefinitions("Auto,Auto");
        resultBar.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 540;
            Grid.SetRow(resultTools, compact ? 1 : 0);
            Grid.SetColumn(resultTools, compact ? 0 : 2);
            Grid.SetColumnSpan(resultTools, compact ? 3 : 1);
            resultBar.RowSpacing = compact ? 4 : 0;
        };
        var context = PageUi.Label();
        ProfileLabels.Set(context, db.Profile, ProfileLabels.Location(db.Profile, schema));
        editor.MinHeight = 70;
        pane.MinHeight = 55;
        Content = PageUi.Rows("Auto,4*,5,Auto,Auto,5*",
            PageUi.Bar(context, run, stop, limit, format, explain, history), editor,
            new GridSplitter
            {
                ResizeDirection = GridResizeDirection.Rows, Background = PageUi.Line,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
            },
            PageUi.Strip(resultBar), pane.FindBar, pane);
        Message("按 Ctrl+Enter 运行选中的 SQL。未选中内容时运行全文。" + (db.Profile.Kind == DbKind.SqlServer
            ? "\nSQL Server 导航中的架构仅用于浏览。请在 SQL 中明确指定架构，例如 [dbo].[表名]。"
            : ""), "就绪");
        AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (pane.FindBar.IsKeyboardFocusWithin) return;
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                await RunAsync();
            }
            else if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                e.Handled = true;
                FormatSql();
            }
            else if (e.Key == Key.Escape && IsRunning)
            {
                e.Handled = true;
                Stop();
            }
        }, RoutingStrategies.Tunnel);
    }

    private void FormatSql()
    {
        if (db.Profile.Kind == DbKind.SqlServer) return;
        try
        {
            bool selection = editor.SelectionLength > 0;
            int start = selection ? editor.SelectionStart : 0;
            string before = selection ? editor.SelectedText : Sql;
            var after = SqlTools.Format(before);
            if (after == before) return;
            editor.Document.Replace(start, before.Length, after);
            if (selection) editor.Select(start, after.Length);
        }
        catch (Exception error) { pane.Summary(error.Message, PageUi.Red); }
    }

    private async Task HistoryAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var all = db.History.Where(item => item.Schema == schema).ToArray();
        if (all.Length == 0)
        {
            await Dialogs.AlertAsync(owner, "执行历史", "当前连接在此库中还没有成功执行的查询。");
            return;
        }
        var dialog = new Window
        {
            Title = $"执行历史  ·  {schema}", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 700, Height = 490, MinWidth = 440, MinHeight = 300, ShowInTaskbar = false
        };
        var preview = SqlEditor.Create(db.Profile.Kind, true);
        var list = new ListBox
        {
            ItemsSource = all.Select(h => $"{h.Time}    " + h.Sql[..Math.Min(h.Sql.Length, 120)]
                .ReplaceLineEndings(" ")).ToArray()
        };
        list.SelectionChanged += (_, _) => preview.Text = list.SelectedIndex < 0 ? "" : all[list.SelectedIndex].Sql;
        list.SelectedIndex = 0;
        var open = PageUi.Button("打开查询", "在新标签页打开，不会自动运行", PageUi.Blue);
        open.Click += (_, _) => { if (list.SelectedIndex >= 0) dialog.Close(all[list.SelectedIndex].Sql); };
        var cancel = new Button { Content = "取消", IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = PageUi.Rows("*,*,Auto", list, preview, PageUi.Bar(PageUi.Label("仅保留本次连接的历史"), open, cancel));
        if (await dialog.ShowDialog<string?>(owner) is { } sql) HistoryRequested?.Invoke(sql);
    }

    public async Task RunAsync(bool plan = false)
    {
        if (job != null) return;
        string sql = editor.SelectionLength > 0 ? editor.SelectedText : Sql;
        using var source = new CancellationTokenSource();
        job = source;
        run.IsEnabled = limit.IsEnabled = explain.IsEnabled = false;
        var timer = Stopwatch.StartNew();
        try
        {
            if (plan) sql = SqlTools.Explain(db.Profile.Kind, sql);
            var check = SqlEditor.Inspect(sql, db.Profile.Kind);
            if (!check.HasStatement) { Message("请输入或选中 SQL 后再运行。", "没有可运行的 SQL"); return; }
            if (check.NeedsConfirmation)
            {
                if (db.Profile.ReadOnly)
                {
                    Message("只读连接仅允许运行可识别的查询语句。", "已取消执行", true);
                    return;
                }
                string preview = sql.Length > 500 ? sql[..500] + "…" : sql;
                if (TopLevel.GetTopLevel(this) is not Window owner ||
                    !await Dialogs.ConfirmAsync(owner, "确认运行 SQL",
                        $"{ProfileLabels.Location(db.Profile, schema)}\n\n以下 SQL 可能更改数据、结构或连接设置。确认运行吗？\n\n{preview}"))
                    return;
            }
            source.Token.ThrowIfCancellationRequested();
            stop.IsEnabled = true;
            Message("正在执行查询。按 Esc 可请求停止。", "正在运行…");
            timer.Restart();
            results = await db.QueryAsync(schema, sql, Limits[limit.SelectedIndex], source.Token);
            source.Token.ThrowIfCancellationRequested();
            ResultsLoaded?.Invoke();
            if (!plan) Executed?.Invoke();
            duration = $"{timer.Elapsed.TotalSeconds:0.000} 秒";
            if (results.Count == 0) { Message("执行成功", duration); return; }
            selector.ItemsSource = Enumerable.Range(1, results.Count).Select(i => $"结果 {i} / {results.Count}").ToArray();
            selector.IsEnabled = results.Count > 1;
            selector.IsVisible = results.Count > 1;
            resultLabel.IsVisible = !selector.IsVisible;
            selector.SelectedIndex = 0;
        }
        catch (Exception error)
        {
            if (source.IsCancellationRequested || error is OperationCanceledException)
                Message("已请求停止。已执行的修改可能仍然有效。", "已停止");
            else Message(error.Message, $"执行失败  ·  {timer.Elapsed.TotalSeconds:0.000} 秒", true);
        }
        finally
        {
            job = null;
            run.IsEnabled = limit.IsEnabled = explain.IsEnabled = true;
            stop.IsEnabled = false;
        }
    }

    private void Message(string value, string status, bool error = false)
    {
        results = [];
        selector.ItemsSource = null;
        selector.IsVisible = false;
        resultLabel.IsVisible = true;
        pane.Message(value, status, error);
    }

    private void DisplayResult()
    {
        int index = selector.SelectedIndex;
        if (index < 0 || index >= results.Count) return;
        var result = results[index];
        try
        {
            if (result.Data.Columns.Count == 0) pane.Message(result.Message, duration);
            else pane.Display(result.Data);
            pane.Summary($"{result.Message}  ·  {duration}", result.Truncated ? Brushes.DarkOrange : PageUi.Green);
        }
        catch (Exception error) { pane.Message(error.Message, "无法显示结果", true); }
    }

    public void Stop()
    {
        if (job == null || job.IsCancellationRequested) return;
        stop.IsEnabled = false;
        pane.Summary("正在停止…");
        _ = job.CancelAsync();
    }
}

internal sealed partial class TablePage : UserControl
{
    private enum Tab { Data, Fields, Indexes, Info, Ddl }
    private readonly Button[] tabs =
    [
        PageUi.Button("数据", "浏览记录"), PageUi.Button("结构", "查看字段和注释"),
        PageUi.Button("索引", "查看索引定义"), PageUi.Button("信息", "查看对象信息"),
        PageUi.Button("DDL", "查看创建语句")
    ];
    private readonly Button reload = PageUi.Button("刷新", "重新读取", PageUi.Blue);
    private readonly Button stop = PageUi.Button("停止", "停止读取", PageUi.Red);
    private readonly Button copy = PageUi.Button("复制", "复制创建语句", PageUi.Blue);
    private readonly Button first = PageUi.Button("首页", "第一页");
    private readonly Button previous = PageUi.Button("上一页", "上一页");
    private readonly Button next = PageUi.Button("下一页", "下一页");
    private readonly TextBlock pageNumber = PageUi.Label();
    private readonly TextBlock perPage = PageUi.Label("每页");
    private readonly ComboBox size = PageUi.Picker(84, "100", "250", "500", "1000");
    private readonly ResultsPane pane;
    private readonly Button design = PageUi.Button("设计表", "修改字段、表选项或注释，生成 SQL", PageUi.Blue);
    private readonly Button add = PageUi.Button("新增", "新增记录", PageUi.Green);
    private readonly Button edit = PageUi.Button("编辑", "编辑选定的记录，也可以双击");
    private readonly Button duplicate = PageUi.Button("复制行", "复制选定记录，主键和自增列留空");
    private readonly Button delete = PageUi.Button("删除", "删除选定记录", PageUi.Red);
    private readonly Button import = PageUi.Button("导入 CSV", "以首行字段名匹配，插入新记录");
    private readonly TextBox filter = new() { Watermark = "WHERE 条件，按回车筛选", MaxLength = 8192 };
    private readonly Grid operations;
    private string applied = "";
    private TextEditor? ddl;
    private readonly DbSession db;
    private readonly DbObject obj;
    private DataTable? fields;
    private Tab mode;
    private int offset;
    private int? nextOffset;
    private int PageSize => int.Parse((string)size.SelectedItem!);
    private CancellationTokenSource? job;
    public bool IsRunning => job != null;
    public bool IsWriting { get; private set; }
    public event Action? DesignRequested;
    public event Action? ResultsLoaded;
    internal long ResultBytes => pane.ResultBytes + ResultMemory.Estimate(fields);
    internal long LastUsed { get; private set; } = Stopwatch.GetTimestamp();

    internal bool ReleaseCachedData()
    {
        if (mode != Tab.Data || IsRunning || pane.IsExporting || pane.Content != pane.Grid || pane.ResultBytes == 0)
            return false;
        fields = null;
        pane.ReleaseGrid();
        WireGrid();
        UpdateButtons();
        operations.IsEnabled = first.IsEnabled = previous.IsEnabled = next.IsEnabled = size.IsEnabled = false;
        return true;
    }

    public TablePage(DbSession db, DbObject obj)
    {
        this.db = db;
        this.obj = obj;
        Loaded += (_, _) => LastUsed = Stopwatch.GetTimestamp();
        pane = new ResultsPane(db.Profile.Kind);
        string name = $"{obj.Schema}.{obj.Name}";
        var context = PageUi.Label(name);
        ToolTip.SetTip(context, name + (obj.Comment.Length == 0 ? "" : "\n" + obj.Comment));
        var apply = PageUi.Button("筛选", "应用 WHERE 条件");
        var clear = PageUi.Button("清除", "清除已应用的筛选");
        var mutations = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var action in new[] { add, edit, duplicate, delete, import })
        {
            PageUi.Flat(action);
            mutations.Children.Add(action);
        }
        PageUi.Flat(apply);
        PageUi.Flat(clear);
        filter.BorderBrush = PageUi.Line;
        filter.CornerRadius = new CornerRadius(5);
        mutations.IsVisible = CanWriteRows;
        operations = PageUi.Columns("*,Auto,Auto,Auto", filter, apply, clear, mutations);
        operations.Margin = new Thickness(9, 5);
        operations.RowDefinitions = new RowDefinitions("Auto,Auto");
        operations.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 550 && mutations.IsVisible;
            Grid.SetRow(mutations, narrow ? 1 : 0);
            Grid.SetColumn(mutations, narrow ? 0 : 3);
            Grid.SetColumnSpan(mutations, narrow ? 4 : 1);
            operations.RowSpacing = narrow ? 4 : 0;
        };
        design.IsVisible = !obj.IsView && !db.Profile.ReadOnly;
        Content = PageUi.Rows("Auto,Auto,Auto,*,Auto",
            PageUi.Bar(context, [..tabs, reload, stop, pane.Find, pane.Format, pane.Export, copy, design]), operations, pane.FindBar, pane,
            PageUi.Bar(pane.Status, first, previous, pageNumber, next, perPage, size));
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && pane.Find.IsEnabled)
            {
                e.Handled = true;
                pane.OpenFind();
            }
        }, RoutingStrategies.Tunnel);
        apply.Click += async (_, _) => await ApplyAsync();
        clear.Click += async (_, _) => { filter.Text = ""; await ApplyAsync(); };
        filter.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await ApplyAsync();
        };
        design.Click += (_, _) => DesignRequested?.Invoke();
        add.Click += async (_, _) => await WriteAsync(RowAction.Create);
        edit.Click += async (_, _) => await WriteAsync(RowAction.Edit);
        duplicate.Click += async (_, _) => await WriteAsync(RowAction.Duplicate);
        delete.Click += async (_, _) => await WriteAsync(RowAction.Delete);
        import.Click += async (_, _) => await WriteAsync(RowAction.Import);
        WireGrid();
        for (int i = 0; i < tabs.Length; i++)
        {
            var target = (Tab)i;
            tabs[i].Click += async (_, _) =>
            {
                if (IsRunning || mode == target) return;
                mode = target;
                await ReloadAsync();
            };
        }
        reload.Click += async (_, _) => await ReloadAsync();
        stop.Click += (_, _) => Stop();
        first.Click += async (_, _) => await LoadPageAsync(0);
        previous.Click += async (_, _) => await LoadPageAsync(Math.Max(0, offset - PageSize));
        next.Click += async (_, _) =>
        {
            if (nextOffset is int target) await LoadPageAsync(target);
        };
        size.SelectionChanged += async (_, _) =>
        {
            if (mode == Tab.Data && size.SelectedIndex >= 0) await LoadPageAsync(0);
        };
        copy.Click += async (_, _) =>
        {
            try
            {
                if (ddl == null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(ddl.Text);
                pane.Summary("已复制创建语句", PageUi.Green);
            }
            catch (Exception error) { pane.Summary(error.Message, PageUi.Red); }
        };
        UpdateButtons();
    }

    private void WireGrid()
    {
        pane.Grid.ContextRequested += CellContext;
        pane.Grid.SelectionChanged += (_, _) => UpdateSelection();
        pane.Grid.DoubleTapped += async (_, e) =>
        {
            if (mode != Tab.Data || !CanWriteRows || !edit.IsEnabled) return;
            if (e.Source is Control source && source.FindAncestorOfType<DataGridRow>() != null)
                await WriteAsync(RowAction.Edit);
        };
    }

    private void UpdateButtons()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            PageUi.Select(tabs[i], (int)mode == i);
            tabs[i].IsEnabled = !IsRunning;
        }
        operations.IsVisible = mode == Tab.Data;
        operations.IsEnabled = design.IsEnabled = reload.IsEnabled = !IsRunning;
        UpdateSelection();
        stop.IsEnabled = IsRunning;
        pane.Find.IsVisible = pane.Format.IsVisible = pane.Export.IsVisible = mode != Tab.Ddl;
        copy.IsVisible = mode == Tab.Ddl;
        copy.IsEnabled = !IsRunning && ddl?.Document.TextLength > 0;
        first.IsVisible = previous.IsVisible = pageNumber.IsVisible = next.IsVisible =
            perPage.IsVisible = size.IsVisible = mode == Tab.Data;
        first.IsEnabled = previous.IsEnabled = !IsRunning && offset > 0;
        next.IsEnabled = !IsRunning && nextOffset.HasValue;
        size.IsEnabled = !IsRunning;
        pageNumber.Text = $"第 {offset / PageSize + 1} 页";
    }

    private void UpdateSelection()
    {
        bool single = CanWriteRows && !IsRunning && mode == Tab.Data && pane.Grid.SelectedItems.Count == 1 &&
            pane.Grid.SelectedItem is DataRow row && !DbSession.RowOmitted(row);
        duplicate.IsEnabled = single;
        edit.IsEnabled = delete.IsEnabled = single && fields?.AsEnumerable().Any(r => $"{r[3]}" is "PRI" or "是") == true;
    }

    private Task ApplyAsync()
    {
        if (IsRunning) return Task.CompletedTask;
        applied = filter.Text?.Trim() ?? "";
        return LoadPageAsync(0);
    }

    private bool CanWriteRows => !obj.IsView && !db.Profile.ReadOnly && db.Profile.Kind != DbKind.SqlServer;

    private async Task WriteAsync(RowAction action)
    {
        if (IsRunning || mode != Tab.Data || !CanWriteRows ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var source = pane.Grid.SelectedItem as DataRow;
        if (action is not (RowAction.Create or RowAction.Import) && (source == null || pane.Grid.SelectedItems.Count != 1))
            return;
        using var cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        job = cancel;
        IsWriting = true;
        UpdateButtons();
        string location = $"{ProfileLabels.Location(db.Profile, obj.Schema)}.{obj.Name}";
        string success;
        try
        {
            if (action == RowAction.Import)
            {
                var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "导入 CSV", AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
                });
                if (files.Count == 0) return;
                using var file = files[0];
                ct.ThrowIfCancellationRequested();
                if (!await Dialogs.ConfirmAsync(owner, "确认导入",
                    $"将 {file.Name} 中的记录插入 {location}？\n\n文件需为 UTF-8，首行为字段名。未加引号的 \\N 表示 NULL，空字段表示空字符串。最多 8 MB、10,000 行。")) return;
                await using var stream = await file.OpenReadAsync();
                pane.Summary("正在导入…");
                int count = await db.ImportAsync(obj, stream, ct);
                success = $"已导入 {count:N0} 条";
            }
            else if (action == RowAction.Delete)
            {
                string key = string.Join("\n", fields!.AsEnumerable().Where(r => $"{r[3]}" is "PRI" or "是")
                    .Select(r => $"{r[0]} = {source![(string)r[0]]}"));
                if (!await Dialogs.ConfirmAsync(owner, "删除记录", $"确定从 {location} 删除这条记录？\n\n{key}")) return;
                await db.ChangeAsync(obj, source, null, ct);
                success = "记录已删除";
            }
            else
            {
                var metadata = await db.FieldsAsync(obj, ct);
                ct.ThrowIfCancellationRequested();
                var dialog = new RecordDialog(location, action, metadata, action == RowAction.Create ? null : source);
                var values = await dialog.ShowDialog<Dictionary<string, string?>?>(owner);
                if (values == null) return;
                await db.ChangeAsync(obj, action == RowAction.Edit ? source : null, values, ct);
                success = action == RowAction.Edit ? "记录已修改" : "记录已插入";
            }
        }
        catch (Exception error)
        {
            if (ct.IsCancellationRequested || error is OperationCanceledException)
                pane.Summary("已请求停止，请刷新确认写入结果。");
            else if (owner.IsVisible) await Dialogs.AlertAsync(owner, "写入失败", error.Message);
            return;
        }
        finally
        {
            IsWriting = false;
            job = null;
            UpdateButtons();
        }
        if (ct.IsCancellationRequested) return;
        await LoadPageAsync(action == RowAction.Delete && source!.Table.Rows.Count == 1 ? Math.Max(0, offset - PageSize) : offset);
        if (pane.Content == pane.Grid) pane.Summary($"{success}  ·  {pane.Status.Text}", PageUi.Green);
    }

    public Task ReloadAsync()
    {
        if (IsRunning) return Task.CompletedTask;
        fields = null;
        return LoadPageAsync(offset);
    }

    private async Task LoadPageAsync(int target)
    {
        if (IsRunning) return;
        using var source = new CancellationTokenSource();
        job = source;
        var token = source.Token;
        offset = target;
        nextOffset = null;
        ddl = null;
        pane.Message("正在读取…", "正在读取…");
        UpdateButtons();
        var watch = Stopwatch.StartNew();
        try
        {
            string summary;
            if (mode == Tab.Ddl)
            {
                var sql = await db.DdlAsync(obj, token);
                token.ThrowIfCancellationRequested();
                ddl = SqlEditor.Create(db.Profile.Kind, true);
                ddl.Text = sql;
                pane.Content = ddl;
                summary = obj.IsView ? "视图定义" : "建表语句";
            }
            else if (mode == Tab.Data)
            {
                var result = await db.PageAsync(obj, target, PageSize, token, applied);
                token.ThrowIfCancellationRequested();
                string warning = "";
                if (fields == null)
                {
                    try { fields = await db.ColumnsAsync(obj, token); }
                    catch (Exception) when (!token.IsCancellationRequested) { warning = "  ·  未能读取字段注释"; }
                    token.ThrowIfCancellationRequested();
                }
                pane.Display(result.Data, fields, target, obj.IsView ? null : obj);
                int count = result.Data.Rows.Count;
                if (result.Truncated && count > 0 && target <= int.MaxValue - count)
                    nextOffset = target + count;
                summary = count == 0 ? "本页没有记录" : $"第 {target + 1L} – {target + (long)count} 条记录";
                if (result.Message.Length > 0) summary += $"  ·  {result.Message}";
                if (applied.Length > 0) summary = "已筛选  ·  " + summary;
                summary += warning;
            }
            else
            {
                var table = mode switch
                {
                    Tab.Fields => await db.ColumnsAsync(obj, token),
                    Tab.Indexes => await db.IndexesAsync(obj, token),
                    _ => await db.InfoAsync(obj, token)
                };
                token.ThrowIfCancellationRequested();
                pane.Display(table);
                summary = mode switch
                {
                    Tab.Fields => $"{table.Rows.Count} 个字段",
                    Tab.Indexes => $"{table.Rows.Count} 条索引记录",
                    _ => obj.IsView ? "视图信息" : "表信息"
                };
            }
            pane.Summary($"{summary}  ·  {watch.Elapsed.TotalSeconds:0.000} 秒");
        }
        catch (Exception error)
        {
            if (source.IsCancellationRequested || error is OperationCanceledException)
                pane.Message("点击刷新重新读取。", "已停止");
            else pane.Message(error.Message, "读取失败，可刷新重试", true);
        }
        finally
        {
            job = null;
            UpdateButtons();
            if (!token.IsCancellationRequested && pane.Content == pane.Grid) ResultsLoaded?.Invoke();
        }
    }

    public void Stop()
    {
        if (job == null || job.IsCancellationRequested) return;
        stop.IsEnabled = false;
        pane.Summary("正在停止…");
        _ = job.CancelAsync();
    }
}
