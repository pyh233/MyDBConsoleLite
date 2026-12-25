using System.Data;
using System.Diagnostics;

namespace MyDBConsoleLite;

internal sealed partial class TablePage : UserControl
{
    private enum Tab { Data, Structure, Indexes, Ddl }

    private readonly DbSession session;
    private readonly DbObject obj;
    private readonly DataGridView grid = GridTools.Create();
    private readonly CodeEditor ddl = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "建表 SQL" };
    private readonly Panel document = new() { Dock = DockStyle.Fill, Padding = new Padding(14), BackColor = Color.White };
    private readonly TextBox errorText = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
        ReadOnly = true, BorderStyle = BorderStyle.None, ForeColor = PageStyle.Red, BackColor = Color.White
    };

    private readonly ToolStripButton[] tabs =
    [
        PageStyle.Button("数据", "分页查看记录", PageStyle.Ink),
        PageStyle.Button("结构", "查看字段及注释", PageStyle.Ink),
        PageStyle.Button("索引", "查看索引定义", PageStyle.Ink),
        PageStyle.Button("DDL", "查看创建语句", PageStyle.Ink)
    ];
    private readonly ToolStripButton reload = PageStyle.Button("刷新", "重新读取当前内容", PageStyle.Blue);
    private readonly ToolStripButton stop = PageStyle.Button("停止", "取消读取", PageStyle.Red);
    private readonly ToolStripButton find = PageStyle.Button("查找", "查找当前页，不重新读取  Ctrl+F", PageStyle.Blue);
    private readonly ToolStripButton export = PageStyle.Button("导出", "导出当前页为 CSV、JSON 或 SQL", PageStyle.Blue);
    private readonly ToolStripButton copy = PageStyle.Button("复制 DDL", "复制创建语句", PageStyle.Blue);
    private readonly ToolStripButton first = PageStyle.Button("首页", "回到第一页", PageStyle.Blue);
    private readonly ToolStripButton previous = PageStyle.Button("上一页", "上一页", PageStyle.Blue);
    private readonly ToolStripButton next = PageStyle.Button("下一页", "下一页", PageStyle.Blue);
    private readonly ToolStripComboBox sizePicker = PageStyle.Picker(72, "100", "250", "500", "1000");
    private readonly ToolStripLabel pageLabel = new("第 1 页");
    private readonly ToolStripLabel perPage = new("每页");
    private readonly PageStyle.InfoLabel status = new() { ForeColor = PageStyle.Muted, AutoToolTip = false };
    private CancellationTokenSource? loading;
    private DataTable? fields;
    private Tab tab;
    private int offset;
    private int? nextOffset;
    private int PageSize => int.Parse((string)sizePicker.SelectedItem!);
    public DataGridView? CurrentGrid => grid.ColumnCount > 0 && loading is null && tab != Tab.Ddl ? grid : null;

    internal event Action? DataLoaded;
    internal bool IsExporting { get; private set; }
    internal long ResultBytes => ResultMemory.Estimate(grid.DataSource as DataTable) + ResultMemory.Estimate(fields);

    internal bool ReleaseCachedPage()
    {
        if (tab != Tab.Data || loading != null || IsWriting || IsExporting || IsDisposed || Disposing ||
            grid.IsCurrentCellInEditMode || grid.DataSource is not DataTable)
            return false;
        // No implicit re-query on activation. Keep the filter, offset, page size and tab.
        fields = null;
        nextOffset = null;
        grid.DataSource = null;
        grid.Columns.Clear();
        ShowText("已释放后台表格数据。页码和筛选条件已保留，点击“刷新”可重新读取。", true);
        errorText.ForeColor = PageStyle.Muted;
        SetStatus("缓存已释放，点击刷新重新读取");
        UpdateButtons();
        return true;
    }

    public TablePage(DbSession session, DbObject obj)
    {
        this.session = session;
        this.obj = obj;
        ddl.Dialect = session.Profile.Kind;
        if (session.Profile.Kind == DbKind.SqlServer) export.ToolTipText = "导出当前页为 CSV 或 JSON";
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        find.Click += (_, _) => GridTools.FindOnPage(grid);
        var bar = PageStyle.Bar(tabs[0], tabs[1], tabs[2], tabs[3], new ToolStripSeparator(), reload, stop, find, export, copy);
        var footer = PageStyle.Bar(first, previous, pageLabel, next, perPage, sizePicker, status);
        footer.Dock = DockStyle.Bottom;
        footer.BackColor = PageStyle.Light;
        document.Controls.AddRange([ddl, errorText]);
        document.Visible = false;
        Controls.AddRange([grid, document, footer, RecordTools(), bar]);
        for (int i = 0; i < tabs.Length; i++)
        {
            Tab target = (Tab)i;
            tabs[i].Click += async (_, _) =>
            {
                if (loading != null || tab == target) return;
                tab = target;
                await ReloadAsync();
            };
        }
        first.Click += async (_, _) => await LoadPageAsync(0);
        previous.Click += async (_, _) => await LoadPageAsync(Math.Max(0, offset - PageSize));
        next.Click += async (_, _) =>
        {
            if (nextOffset is int target) await LoadPageAsync(target);
        };
        sizePicker.SelectedIndexChanged += async (_, _) => await LoadPageAsync(0);
        reload.Click += async (_, _) => await ReloadAsync();
        stop.Click += (_, _) =>
        {
            if (loading is null) return;
            stop.Enabled = false;
            SetStatus("正在停止…");
            _ = loading.CancelAsync();
        };
        export.Click += (_, _) =>
        {
            if (IsExporting || CurrentGrid == null) return;
            IsExporting = true;
            try
            {
                GridTools.Export(grid, session.Profile.Kind, tab == Tab.Data && !obj.IsView ? obj : null,
                    tab == Tab.Data ? fields : null);
            }
            finally
            {
                IsExporting = false;
                if (!IsDisposed && !Disposing) DataLoaded?.Invoke();
            }
        };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(ddl.Text);
                SetStatus("已复制创建语句");
            }
            catch (Exception error) { SetStatus(error.Message, true); }
        };
        UpdateButtons();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == (Keys.Control | Keys.F) && CurrentGrid != null)
        {
            GridTools.FindOnPage(grid);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }

    private void UpdateButtons()
    {
        bool ready = loading is null;
        for (int i = 0; i < tabs.Length; i++)
        {
            var item = tabs[i];
            item.Checked = (int)tab == i;
            item.ForeColor = item.Checked ? Color.White : PageStyle.Ink;
            item.Enabled = ready;
        }
        UpdateRecordButtons();
        reload.Enabled = ready;
        stop.Enabled = !ready;
        find.Visible = export.Visible = tab != Tab.Ddl;
        find.Enabled = export.Enabled = CurrentGrid != null;
        copy.Visible = tab == Tab.Ddl;
        copy.Enabled = ready && ddl.TextLength > 0;
        first.Visible = previous.Visible = next.Visible = pageLabel.Visible =
            perPage.Visible = sizePicker.Visible = tab == Tab.Data;
        first.Enabled = previous.Enabled = ready && offset > 0;
        next.Enabled = ready && nextOffset.HasValue;
        sizePicker.Enabled = ready;
        pageLabel.Text = $"第 {offset / PageSize + 1} 页";
    }

    public Task ReloadAsync()
    {
        if (loading != null || IsExporting || IsDisposed || Disposing) return Task.CompletedTask;
        fields = null;
        return LoadPageAsync(offset);
    }

    private async Task LoadPageAsync(int target)
    {
        if (loading != null || IsExporting || IsDisposed || Disposing) return;
        using var source = new CancellationTokenSource();
        loading = source;
        var token = source.Token;
        int limit = PageSize;
        nextOffset = null;
        offset = target;
        grid.DataSource = null;
        grid.Columns.Clear();
        ddl.Clear();
        document.Visible = false;
        grid.Visible = true;
        UpdateButtons();
        SetStatus("正在读取…");
        var watch = Stopwatch.StartNew();
        try
        {
            string summary;
            if (tab == Tab.Ddl)
            {
                string sql = await session.DdlAsync(obj, token);
                token.ThrowIfCancellationRequested();
                ShowText(sql, false);
                summary = obj.IsView ? "视图定义" : "建表语句";
            }
            else if (tab == Tab.Data)
            {
                var page = await session.PageAsync(obj, target, limit, token, condition);
                token.ThrowIfCancellationRequested();
                string warning = "";
                if (fields is null)
                {
                    try { fields = await session.ColumnsAsync(obj, token); }
                    catch (Exception) when (!token.IsCancellationRequested) { warning = "  ·  未能读取字段注释"; }
                    token.ThrowIfCancellationRequested();
                }
                GridTools.Bind(grid, page.Data, fields, target);
                int count = page.Data.Rows.Count;
                if (page.Truncated && count > 0 && target <= int.MaxValue - count)
                    nextOffset = target + count;
                summary = count == 0 ? "本页没有记录" : $"第 {target + 1L} – {target + (long)count} 条记录";
                if (page.Message.Length > 0) summary += $"  ·  {page.Message}";
                summary += warning;
            }
            else
            {
                bool structure = tab == Tab.Structure;
                var data = structure ? await session.ColumnsAsync(obj, token) : await session.IndexesAsync(obj, token);
                token.ThrowIfCancellationRequested();
                GridTools.Bind(grid, data);
                summary = structure ? $"{data.Rows.Count} 个字段" : $"{data.Rows.Count} 条索引记录";
            }
            SetStatus($"{summary}  ·  {watch.Elapsed.TotalSeconds:0.000} 秒");
        }
        catch (Exception error)
        {
            if (!IsDisposed && !Disposing)
            {
                grid.DataSource = null;
                grid.Columns.Clear();
                if (source.IsCancellationRequested) SetStatus("已停止读取");
                else
                {
                    ShowText(error.Message, true);
                    SetStatus("读取失败，可刷新重试", true);
                }
            }
        }
        finally
        {
            loading = null;
            if (!IsDisposed && !Disposing)
            {
                UpdateButtons();
                if (ResultBytes > 0) DataLoaded?.Invoke();
            }
        }
    }

    private void SetStatus(string text, bool error = false)
    {
        status.ForeColor = error ? PageStyle.Red : PageStyle.Muted;
        status.ToolTipText = status.Text = text;
    }

    private void ShowText(string text, bool error)
    {
        grid.Visible = false;
        ddl.Visible = !error;
        errorText.Visible = error;
        if (error)
        {
            errorText.ForeColor = PageStyle.Red;
            errorText.Text = text;
        }
        else ddl.Text = text;
        document.Visible = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ = loading?.CancelAsync();
        base.Dispose(disposing);
    }
}
