using System.Data;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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

    internal static ComboBox Picker(int width, params string[] options) => new()
    {
        ItemsSource = options, SelectedIndex = options.Length > 0 ? 0 : -1,
        Width = width, VerticalAlignment = VerticalAlignment.Center, FontSize = 13
    };

    internal static TextBlock Label(string text = "") => new()
    {
        Text = text, FontSize = 13, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0)
    };

    internal static Border Bar(TextBlock status, params Control[] controls)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var item in controls) actions.Children.Add(item);
        DockPanel.SetDock(actions, Dock.Left);
        return new Border
        {
            Background = Light, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(9, 6),
            Child = new DockPanel { Children = { actions, status } }
        };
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
}

internal static class ResultsGrid
{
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
        grid.LoadingRow += (_, e) =>
        {
            long offset = grid.Tag is int value ? value : 0;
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
        var metadata = new Dictionary<string, (string Type, string Comment)>(StringComparer.Ordinal);
        if (fields is { Columns.Count: >= 3 })
            foreach (DataRow row in fields.Rows)
                metadata[$"{row[0]}"] = ($"{row[1]}", $"{row[2]}");

        bool detailed = false;
        foreach (DataColumn field in data.Columns)
        {
            int index = field.Ordinal;
            string type = field.ExtendedProperties["Type"] as string ?? "";
            string comment = "";
            if (metadata.TryGetValue(field.ColumnName, out var detail))
            {
                if (detail.Type.Length > 0) type = detail.Type;
                comment = detail.Comment;
            }
            var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = PageUi.Label(field.Caption);
            title.FontWeight = FontWeight.SemiBold;
            title.Foreground = PageUi.Ink;
            header.Children.Add(title);
            if (type.Length > 0)
            {
                detailed = true;
                var info = PageUi.Label(type);
                info.Foreground = PageUi.Blue;
                info.FontSize = 12;
                header.Children.Add(info);
            }
            ToolTip.SetTip(header, string.Join("\n", new[] { field.Caption, type, comment }.Where(s => s.Length > 0)));
            int width = Math.Max(Width(field.Caption), Width(type));
            for (int i = 0; i < Math.Min(20, data.Rows.Count); i++)
                width = Math.Max(width, Width($"{data.Rows[i][index]}"));
            bool numeric = type.Split('(', ' ', '[')[0].ToUpperInvariant() is
                "INT" or "INT2" or "INT4" or "INT8" or "INTEGER" or "BIGINT" or "TINYINT" or "SMALLINT" or
                "MEDIUMINT" or "NUMERIC" or "DECIMAL" or "REAL" or "FLOAT" or "DOUBLE" or "MONEY";
            grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = header, Width = new DataGridLength(Math.Clamp(width + 34, 86, 350)),
                CellTemplate = new FuncDataTemplate<DataRow>((row, _) =>
                {
                    object value = row[index];
                    bool missing = value is DBNull;
                    string text = missing ? "NULL" : $"{value}";
                    var cell = PageUi.Label(text.Length > 512 ? text[..512] + "…" : text);
                    cell.Margin = new Thickness(10, 0);
                    cell.TextAlignment = numeric && !missing ? TextAlignment.Right : TextAlignment.Left;
                    cell.Foreground = missing ? PageUi.Muted : PageUi.Ink;
                    if (text.Length > 18) ToolTip.SetTip(cell, cell.Text);
                    return cell;
                })
            });
        }
        grid.ColumnHeaderHeight = detailed ? 51 : 35;
        grid.ItemsSource = data.Rows.Cast<DataRow>().ToArray();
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

    internal static async Task ExportAsync(Window owner, DataTable data)
    {
        using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出当前结果为 CSV", SuggestedFileName = "查询结果.csv",
            DefaultExtension = "csv", ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("CSV 文件") { Patterns = ["*.csv"] }]
        });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek) stream.SetLength(0);
        await Task.Run(() => WriteCsv(stream, data));
    }

    internal static void WriteCsv(Stream stream, DataTable data)
    {
        static string Cell(object? value) => value is null or DBNull ? "" : "\"" + $"{value}".Replace("\"", "\"\"") + "\"";
        using var writer = new StreamWriter(stream, new UTF8Encoding(true), 16384, leaveOpen: true) { NewLine = "\r\n" };
        writer.WriteLine(string.Join(",", data.Columns.Cast<DataColumn>().Select(c => Cell(c.Caption))));
        foreach (DataRow row in data.Rows) writer.WriteLine(string.Join(",", row.ItemArray.Select(Cell)));
    }
}

internal sealed class ResultsPane : ContentControl
{
    private readonly DataGrid grid = ResultsGrid.Create();
    private readonly SelectableTextBlock text = new() { Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer note;
    private DataTable? displayed;
    internal readonly Button Export = PageUi.Button("导出", "导出当前显示的记录为 CSV", PageUi.Blue);
    internal readonly TextBlock Status = PageUi.Label();

    internal ResultsPane()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        note = new ScrollViewer { Content = text };
        Export.IsEnabled = false;
        Export.Click += async (_, _) =>
        {
            if (displayed == null || TopLevel.GetTopLevel(this) is not Window owner) return;
            try { await ResultsGrid.ExportAsync(owner, displayed); }
            catch (Exception error) { await Dialogs.AlertAsync(owner, "导出失败", error.Message); }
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
        grid.ItemsSource = null;
        grid.Columns.Clear();
        Export.IsEnabled = false;
        text.Text = message;
        text.Foreground = error ? PageUi.Red : PageUi.Muted;
        Content = note;
        Summary(summary, text.Foreground);
    }

    internal void Display(DataTable data, DataTable? fields = null, int offset = 0)
    {
        ResultsGrid.Bind(grid, data, fields, offset);
        displayed = data;
        Export.IsEnabled = data.Columns.Count > 0;
        Content = grid;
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
    private readonly ResultsPane pane = new();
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
    public bool IsRunning => job != null;

    public QueryPage(DbSession db, string schema, string sql)
    {
        this.db = db;
        this.schema = schema;
        editor = SqlEditor.Create(db.Profile.Kind);
        editor.Text = sql;
        editor.TextChanged += (_, _) => Dirty = true;
        editor.TextArea.SelectionChanged += (_, _) => run.Content = editor.SelectionLength > 0 ? "运行选中" : "运行";
        Loaded += (_, _) => editor.TextArea.Focus();
        limit.SelectedIndex = 1;
        ToolTip.SetTip(limit, "每个结果集最多显示的记录数");
        selector.SelectionChanged += (_, _) => DisplayResult();
        run.Classes.Add("accent");
        run.Click += async (_, _) => await RunAsync();
        stop.Click += (_, _) => Stop();
        stop.IsEnabled = false;
        var context = PageUi.Label($"{db.Profile.Name}  /  {schema}" + (db.Profile.ReadOnly ? "  ·  只读" : ""));
        ToolTip.SetTip(context, context.Text);
        editor.MinHeight = 70;
        pane.MinHeight = 55;
        Content = PageUi.Rows("Auto,4*,5,Auto,5*",
            PageUi.Bar(context, run, stop, limit), editor,
            new GridSplitter
            {
                ResizeDirection = GridResizeDirection.Rows, Background = PageUi.Line,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
            },
            PageUi.Bar(pane.Status, selector, pane.Export), pane);
        Message("按 Ctrl+Enter 运行选中的 SQL。未选中内容时运行全文。", "就绪");
        AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                await RunAsync();
            }
            else if (e.Key == Key.Escape && IsRunning)
            {
                e.Handled = true;
                Stop();
            }
        }, RoutingStrategies.Tunnel);
    }

    public async Task RunAsync()
    {
        if (job != null) return;
        string sql = editor.SelectionLength > 0 ? editor.SelectedText : Sql;
        using var source = new CancellationTokenSource();
        job = source;
        run.IsEnabled = limit.IsEnabled = false;
        var timer = Stopwatch.StartNew();
        try
        {
            var check = SqlEditor.Inspect(sql, db.Profile.Kind);
            if (!check.HasStatement) { pane.Summary("没有可运行的 SQL"); return; }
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
                        $"{db.Profile.Name}  /  {schema}\n\n以下 SQL 可能更改数据、结构或连接设置。确认运行吗？\n\n{preview}"))
                    return;
            }
            source.Token.ThrowIfCancellationRequested();
            stop.IsEnabled = true;
            Message("正在执行查询。按 Esc 可请求停止。", "正在运行…");
            timer.Restart();
            results = await db.QueryAsync(schema, sql, Limits[limit.SelectedIndex], source.Token);
            duration = $"{timer.Elapsed.TotalSeconds:0.000} 秒";
            if (results.Count == 0) { Message("执行成功", duration); return; }
            selector.ItemsSource = Enumerable.Range(1, results.Count).Select(i => $"结果 {i} / {results.Count}").ToArray();
            selector.IsEnabled = results.Count > 1;
            selector.IsVisible = true;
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
            run.IsEnabled = limit.IsEnabled = true;
            stop.IsEnabled = false;
        }
    }

    private void Message(string value, string status, bool error = false)
    {
        results = [];
        selector.ItemsSource = null;
        selector.IsVisible = false;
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

internal sealed class TablePage : UserControl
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
    private readonly ResultsPane pane = new();
    private readonly TextEditor ddl;
    private readonly DbSession db;
    private readonly DbObject obj;
    private DataTable? fields;
    private Tab mode;
    private int offset;
    private int? nextOffset;
    private int PageSize => int.Parse((string)size.SelectedItem!);
    private CancellationTokenSource? job;
    public bool IsRunning => job != null;

    public TablePage(DbSession db, DbObject obj)
    {
        this.db = db;
        this.obj = obj;
        ddl = SqlEditor.Create(db.Profile.Kind, true);
        string name = $"{obj.Schema}.{obj.Name}";
        var context = PageUi.Label(name);
        ToolTip.SetTip(context, name + (obj.Comment.Length == 0 ? "" : "\n" + obj.Comment));
        Content = PageUi.Rows("Auto,*,Auto",
            PageUi.Bar(context, [..tabs, reload, stop, pane.Export, copy]), pane,
            PageUi.Bar(pane.Status, first, previous, pageNumber, next, perPage, size));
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
                if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(ddl.Text);
                pane.Summary("已复制创建语句", PageUi.Green);
            }
            catch (Exception error) { pane.Summary(error.Message, PageUi.Red); }
        };
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            tabs[i].Classes.Set("accent", (int)mode == i);
            tabs[i].IsEnabled = !IsRunning;
        }
        reload.IsEnabled = !IsRunning;
        stop.IsEnabled = IsRunning;
        pane.Export.IsVisible = mode != Tab.Ddl;
        copy.IsVisible = mode == Tab.Ddl;
        copy.IsEnabled = !IsRunning && ddl.Text.Length > 0;
        first.IsVisible = previous.IsVisible = pageNumber.IsVisible = next.IsVisible =
            perPage.IsVisible = size.IsVisible = mode == Tab.Data;
        first.IsEnabled = previous.IsEnabled = !IsRunning && offset > 0;
        next.IsEnabled = !IsRunning && nextOffset.HasValue;
        size.IsEnabled = !IsRunning;
        pageNumber.Text = $"第 {offset / PageSize + 1} 页";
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
        ddl.Text = "";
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
                ddl.Text = sql;
                pane.Content = ddl;
                summary = obj.IsView ? "视图定义" : "建表语句";
            }
            else if (mode == Tab.Data)
            {
                var result = await db.PageAsync(obj, target, PageSize, token);
                token.ThrowIfCancellationRequested();
                string warning = "";
                if (fields == null)
                {
                    try { fields = await db.ColumnsAsync(obj, token); }
                    catch (Exception) when (!token.IsCancellationRequested) { warning = "  ·  未能读取字段注释"; }
                    token.ThrowIfCancellationRequested();
                }
                pane.Display(result.Data, fields, target);
                int count = result.Data.Rows.Count;
                if (result.Truncated && count > 0 && target <= int.MaxValue - count)
                    nextOffset = target + count;
                summary = count == 0 ? "本页没有记录" : $"第 {target + 1L} – {target + (long)count} 条记录";
                if (result.Message.Length > 0) summary += $"  ·  {result.Message}";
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
