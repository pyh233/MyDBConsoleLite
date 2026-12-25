using System.Data;
using System.Text;

namespace MyDBConsoleLite;

internal sealed partial class MainForm
{
    private sealed class Page : TabPage
    {
        internal readonly DbSession Db;
        internal readonly Control Body;
        internal Target Target;
        internal string Title;
        internal string? FilePath;
        internal CancellationTokenSource? ReadingList;
        internal long LastUse;

        protected override void Dispose(bool disposing)
        {
            if (disposing) _ = ReadingList?.CancelAsync();
            base.Dispose(disposing);
        }

        internal Page(DbSession db, Target target, string title, Control body)
        {
            Db = db;
            Target = target;
            Title = title;
            Body = body;
            BackColor = Color.White;
            Controls.Add(body);
            if (body is QueryPage query) query.DirtyChanged += UpdateTitle;
            UpdateTitle();
        }

        internal void UpdateTitle()
        {
            Text = (Body is QueryPage { Dirty: true } ? "● " : "") + Title.Replace("&", "&&");
            ToolTipText = $"{PageStyle.Label(Db.Profile)} / {Target.Schema} / {Title}";
        }

        internal Target Selection()
        {
            if (Body is not DataGridView grid || grid.ColumnCount == 0 || grid.CurrentRow == null) return Target;
            string name = $"{grid.CurrentRow.Cells[0].Value}";
            return Target.Group == "查询" ? Target with { Query = name } :
                Target with { Object = new DbObject(Target.Schema, name, Target.Group == "视图",
                    grid.CurrentRow.DataBoundItem is DataRowView row && row.Row.Table.Columns.Contains("注释")
                        ? $"{row["注释"]}" : "") };
        }
    }

    private void AddPage(Page page)
    {
        welcome.Visible = false;
        tabs.TabPages.Add(page);
        Present(page);
    }

    private long usage;

    private void ActivatedPage()
    {
        welcome.Visible = Active == null;
        if (Active is { } page) page.LastUse = ++usage;
        FocusTarget(Active?.Selection() ?? tree.SelectedNode?.Tag as Target);
        TrimTableCache();
    }

    private void TrimTableCache()
    {
        if (closing.IsCancellationRequested || Disposing || IsDisposed) return;
        var pages = AllPages.Where(p => !p.IsDisposed && !p.Disposing).ToArray();
        long total = pages.Sum(p => p.Body switch
        {
            QueryPage query => query.ResultBytes,
            TablePage table => table.ResultBytes,
            DataGridView grid => ResultMemory.Estimate(grid.DataSource as DataTable),
            _ => 0L
        });
        if (total <= ResultMemory.CacheBudget) return;
        // Only hidden table pages are reclaimable. Detached windows and SQL results
        // can hold state that must not be discarded or automatically executed again.
        foreach (var page in pages.Where(p => p.Body is TablePage && p != Active && !detached.ContainsKey(p))
                     .OrderBy(p => p.LastUse))
        {
            var table = (TablePage)page.Body;
            long bytes = table.ResultBytes;
            if (bytes > 0 && table.ReleaseCachedPage()) total -= bytes;
            if (total <= ResultMemory.CacheBudget) break;
        }
    }

    private bool CanClose(Page[] pages)
    {
        if (pages.Any(p => p.Body is TablePage { IsExporting: true } or QueryPage { IsExporting: true }))
        {
            Warn("请先等待导出完成，或在导出窗口中取消操作。");
            return false;
        }
        if (pages.FirstOrDefault(p => p.Body is TablePage { IsWriting: true }) is { } writing)
        {
            Present(writing);
            MessageBox.Show(OwnerOf(writing), "记录正在写入。请等待操作完成，或点击停止后再关闭。", "关闭选项卡");
            return false;
        }
        if (pages.FirstOrDefault(p => p.Body is QueryPage { IsRunning: true }) is { } running &&
            MessageBox.Show(OwnerOf(running), "查询仍在运行。关闭页面会请求取消，已执行的修改可能仍然有效。是否继续？",
                "关闭查询", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return false;
        foreach (var page in pages)
        {
            if (page.Body is not QueryPage { Dirty: true }) continue;
            Present(page);
            var answer = MessageBox.Show(OwnerOf(page), $"是否保存对“{page.Title}”的修改？", "关闭查询",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel || answer == DialogResult.Yes && !Save(page, false)) return false;
        }
        return true;
    }

    private void ClosePage(Page? page)
    {
        if (page != null) ClosePages([page]);
    }

    private void ClosePages(Page[] pages)
    {
        // Do not discard a single tab until the whole selection has passed all prompts.
        if (pages.Length == 0 || !CanClose(pages)) return;
        foreach (var page in pages) RemovePage(page);
    }

    private void RemovePage(Page page)
    {
        if (detached.Remove(page, out var window))
        {
            window.Dispose();
            return;
        }
        tabs.TabPages.Remove(page);
        page.Dispose();
        ActivatedPage();
    }

    private bool SelectDatabase(out DbSession db, out string schema)
    {
        schema = current?.Schema ?? "";
        if (current != null && schema.Length != 0 && sessions.TryGetValue(current.Id, out var selected))
        {
            db = selected;
            return true;
        }
        db = null!;
        Warn("请先在左侧连接并选择一个数据库或架构。");
        return false;
    }

    private void NewQuery()
    {
        if (SelectDatabase(out var db, out var schema)) AddQuery(db, schema, "");
    }

    private QueryPage AddQuery(DbSession db, string schema, string sql, string? title = null,
        string? savedName = null, string? path = null)
    {
        var editor = new QueryPage(db, schema, sql);
        var page = new Page(db, new Target(db.Profile.Id, schema, "查询", Query: savedName),
            title ?? $"查询 {++queryIndex}", editor) { FilePath = path };
        editor.ResultsLoaded += TrimTableCache;
        // Tree selection can change independently of an open editor. On focus or
        // execution show the editor's bound target; never retarget SQL from the tree.
        editor.TargetActivated += () =>
        {
            if (!page.IsDisposed && page == Active) FocusTarget(page.Target);
        };
        AddPage(page);
        editor.Select();
        return editor;
    }

    private void OpenFile()
    {
        if (!SelectDatabase(out var db, out var schema)) return;
        using var dialog = new OpenFileDialog { Filter = "SQL 文件|*.sql|所有文件|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { OpenFile(db, schema, dialog.FileName); }
        catch (Exception error) { Warn(error.Message); }
    }

    private void OpenFile(DbSession db, string schema, string path)
    {
        if (FileTab(path) is { } page)
        {
            if (page.Db == db && page.Target.Schema == schema) { Present(page); return; }
            string prompt = $"此文件已在 {PageStyle.Label(page.Db.Profile)} / {page.Target.Schema} 打开。\n\n" +
                $"要在 {PageStyle.Label(db.Profile)} / {schema} 中打开磁盘上的副本吗？原选项卡未保存的修改将留在原处。";
            if (MessageBox.Show(this, prompt, "打开到其他数据库", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            // Keep one file writer. A new target gets its own unsaved editor, never the old session.
            string copy = File.ReadAllText(path, new UTF8Encoding(false, true));
            AddQuery(db, schema, copy, Path.GetFileName(path) + " · 副本").Dirty = true;
            return;
        }
        string text = File.ReadAllText(path, new UTF8Encoding(false, true));
        AddQuery(db, schema, text, Path.GetFileName(path), path: path);
    }

    private Page? FileTab(string path) => AllPages.FirstOrDefault(page =>
        string.Equals(page.FilePath, path, StringComparison.OrdinalIgnoreCase));

    private static Form OwnerOf(Page page)
    {
        return page.FindForm() ?? throw new InvalidOperationException("选项卡已关闭。");
    }

    private IEnumerable<SavedQuery> Saved(Target t) => store.Queries
        .Where(q => q.Connection == t.Id && q.Schema == t.Schema).OrderBy(q => q.Name);

    private void OpenQuery(Target t)
    {
        if (Saved(t).FirstOrDefault(q => q.Name == t.Query) is not { } saved ||
            !sessions.TryGetValue(t.Id, out var db)) return;
        var tab = AllPages.FirstOrDefault(p => p.Body is QueryPage && p.Target == t);
        if (tab != null) { Present(tab); return; }
        AddQuery(db, t.Schema, saved.Sql, saved.Name, saved.Name);
    }

    private void DeleteQuery(Target t)
    {
        if (Saved(t).FirstOrDefault(q => q.Name == t.Query) is not { } q) return;
        if (MessageBox.Show(this, $"从本地移除“{q.Name}”？", "删除查询", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            store.Remove(q);
            foreach (var page in AllPages.ToArray())
                if (page.Target == t && page.Body is QueryPage editor)
                {
                    page.Target = t with { Query = null };
                    editor.Dirty = true;
                }
            ReloadLibrary(t);
        }
        catch (Exception error) { Warn(error.Message); }
    }

    private void ReloadLibrary(Target t)
    {
        if (objects.TryGetValue((t.Id, t.Schema), out var list) && SchemaNode(t.Id, t.Schema) is { } node)
            FillSchema(node, list);
        foreach (var page in AllPages.ToArray())
            if (page.Body is DataGridView && page.Target == new Target(t.Id, t.Schema, "查询"))
                _ = Guard(() => RefreshListAsync(page));
    }

    private void SaveActive(bool file)
    {
        if (Active is { Body: QueryPage } page) Save(page, file);
        else Warn("请先选择查询编辑器。");
    }

    private bool Save(Page page, bool file)
    {
        var editor = (QueryPage)page.Body;
        var t = page.Target;
        try
        {
            if (file || page.FilePath != null)
            {
                if (file)
                {
                    using var dialog = new SaveFileDialog
                    {
                        FileName = page.Title, Filter = "SQL 文件|*.sql", DefaultExt = "sql", OverwritePrompt = true
                    };
                    if (dialog.ShowDialog(OwnerOf(page)) != DialogResult.OK) return false;
                    if (FileTab(dialog.FileName) is { } other && other != page)
                        throw new InvalidOperationException("该文件已在其他选项卡打开，请换一个文件名。");
                    File.WriteAllText(dialog.FileName, editor.Sql, new UTF8Encoding(false));
                    page.FilePath = dialog.FileName;
                }
                else File.WriteAllText(page.FilePath!, editor.Sql, new UTF8Encoding(false));
                page.Target = t with { Query = null };
                page.Title = Path.GetFileName(page.FilePath!);
            }
            else
            {
                string? name = t.Query ?? ConnectionDialog.Prompt(OwnerOf(page), "将查询保存到当前库的本地查询列表", page.Title)?.Trim();
                if (string.IsNullOrWhiteSpace(name)) return false;
                if (t.Query == null && Saved(t).Any(q => q.Name == name))
                {
                    Warn("此名称已存在，请选择其他名称。");
                    return false;
                }
                store.Save(new SavedQuery(t.Id, t.Schema, name, editor.Sql));
                page.Target = t with { Query = name };
                page.Title = name;
                ReloadLibrary(t);
            }
            editor.Dirty = false;
            page.UpdateTitle();
            status.Text = $"已保存  {page.Title}";
            return true;
        }
        catch (Exception error) { Warn(error.Message); return false; }
    }

    private async Task OpenObjectAsync(Target t)
    {
        if (t.Object == null || !sessions.TryGetValue(t.Id, out var db)) return;
        var existing = AllPages.FirstOrDefault(p => p.Body is TablePage &&
            p.Target.Id == t.Id && p.Target.Schema == t.Schema && p.Target.Object?.Name == t.Object.Name);
        if (existing != null) { Present(existing); return; }
        var body = new TablePage(db, t.Object);
        body.DataLoaded += TrimTableCache;
        AddPage(new Page(db, t, t.Object.Name, body));
        await body.ReloadAsync();
    }

    private void Browse(string group)
    {
        if (!SelectDatabase(out var db, out var schema)) return;
        var target = new Target(db.Profile.Id, schema, group);
        var page = AllPages.FirstOrDefault(p => p.Target == target && p.Body is DataGridView);
        if (page == null)
        {
            var grid = GridTools.Create();
            page = new Page(db, target, $"{group} · {schema}", grid);
            grid.CurrentCellChanged += (_, _) =>
            {
                if (!page.IsDisposed && Active == page) FocusTarget(page.Selection());
            };
            grid.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                if (group == "查询") OpenQuery(page.Selection());
                else _ = Guard(() => OpenObjectAsync(page.Selection()));
            };
            AddPage(page);
        }
        else Present(page);
        _ = Guard(() => RefreshListAsync(page));
    }

    private async Task RefreshListAsync(Page page)
    {
        if (page.IsDisposed || page.Disposing || page.ReadingList != null) return;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        page.ReadingList = read;
        try { await ReadListAsync(page, read.Token); }
        finally { page.ReadingList = null; }
    }

    private async Task ReadListAsync(Page page, CancellationToken token)
    {
        var t = page.Target;
        DataTable data;
        if (t.Group == "表") data = await page.Db.ObjectListAsync(t.Schema, token);
        else
        {
            data = new DataTable();
            if (t.Group == "视图")
            {
                data.Columns.Add("名称");
                data.Columns.Add("注释");
                foreach (var obj in await page.Db.ObjectsAsync(t.Schema, token))
                    if (obj.IsView) data.Rows.Add(obj.Name, obj.Comment);
            }
            else
            {
                data.Columns.Add("查询名称");
                data.Columns.Add("SQL");
                foreach (var q in Saved(t)) data.Rows.Add(q.Name, q.Sql);
            }
        }
        if (page.IsDisposed || page.Disposing || token.IsCancellationRequested) return;
        GridTools.Bind((DataGridView)page.Body, data);
        if (Active != page) TrimTableCache();
        if (Active == page)
        {
            ActivatedPage();
            if (data.Rows.Count == 0)
                status.Text = t.Group == "查询" ? "尚未保存查询。按 Ctrl+N 新建查询，Ctrl+S 保存到此处。" : $"没有可用的{t.Group}";
        }
    }

    private Task RefreshSchemaAsync(Target t) => SchemaNode(t.Id, t.Schema) is TreeNode node ?
        LoadSchemaAsync(node) : Task.CompletedTask;

    private async Task RefreshAsync()
    {
        var target = current;
        var page = Active;
        if (page?.ReadingList != null) return;
        if (page?.Body is TablePage table) await table.ReloadAsync();
        else if (page?.Body is DataGridView) await RefreshListAsync(page);
        if (target != null && current == target && page == Active && page?.IsDisposed != true)
            await RefreshSchemaAsync(target);
    }
}
