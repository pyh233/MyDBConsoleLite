namespace MyDBConsoleLite;

internal sealed partial class MainForm
{
    // All windows share one workspace. A page belongs to exactly one tab strip.
    private readonly Dictionary<Page, TabWindow> detached = [];
    private IEnumerable<Page> AllPages => tabs.TabPages.Cast<Page>().Concat(detached.Keys);

    private static void BringForward(Form window)
    {
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    private void Present(Page page)
    {
        if (detached.TryGetValue(page, out var window)) BringForward(window);
        else
        {
            BringForward(this);
            tabs.SelectedTab = page;
            ActivatedPage();
        }
    }

    private void ConfigureTabs(TabControl strip)
    {
        strip.MouseUp += (_, e) =>
        {
            if (e.Button is not (MouseButtons.Middle or MouseButtons.Right)) return;
            for (int i = 0; i < strip.TabCount; i++)
            {
                if (!strip.GetTabRect(i).Contains(e.Location)) continue;
                var page = (Page)strip.TabPages[i];
                if (e.Button == MouseButtons.Middle) ClosePage(page);
                else TabMenu(strip, page, e.Location);
                return;
            }
        };
        strip.KeyDown += (_, e) =>
        {
            if (!strip.Focused || e.KeyData is not (Keys.Apps or (Keys.Shift | Keys.F10)) ||
                strip.SelectedTab is not Page page) return;
            e.SuppressKeyPress = true;
            var bounds = strip.GetTabRect(strip.SelectedIndex);
            TabMenu(strip, page, new Point(bounds.Left, bounds.Bottom));
        };
    }

    private void TabMenu(TabControl strip, Page page, Point point)
    {
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) => menu.Dispose();
        void Item(string title, Action run, bool enabled = true, string? hint = null)
        {
            var item = menu.Items.Add(title, null, (_, _) =>
            {
                if (page.IsDisposed || strip.IsDisposed || !strip.TabPages.Contains(page)) return;
                try { run(); }
                catch (Exception error) { Warn(error.Message); }
            });
            item.Enabled = enabled;
            item.ToolTipText = hint;
        }
        Page[] Pages() => strip.TabPages.Cast<Page>().ToArray();
        Item("关闭", () => ClosePage(page));
        Item("关闭其他选项卡", () => ClosePages(Pages().Where(p => p != page).ToArray()), strip.TabCount > 1);
        Item("关闭右侧的选项卡", () => ClosePages(Pages().Skip(strip.TabPages.IndexOf(page) + 1).ToArray()),
            strip.TabPages.IndexOf(page) < strip.TabCount - 1);
        Item("全部关闭", () => ClosePages(Pages()));
        menu.Items.Add(new ToolStripSeparator());
        if (strip == tabs) Item("将选项卡移动到新窗口", () => MoveOut(page));
        else Item("将选项卡移回主窗口", () => MoveBack(page));
        var favorite = Reference(page);
        bool saved = favorite != null && store.Favorites.Contains(favorite);
        Item(saved ? "取消收藏" : "添加到收藏夹", () => SetFavorite(favorite!, !saved), favorite != null,
            favorite == null ? "请先保存查询，再添加到收藏夹" : "收藏只记录位置，不保存未提交的编辑");
        Item("在导航窗格中显示", () => _ = Guard(() => RevealAsync(page.Target)));
        menu.Show(strip, point);
    }

    private void MoveOut(Page page)
    {
        if (detached.ContainsKey(page) || !tabs.TabPages.Contains(page)) return;
        int index = tabs.TabPages.IndexOf(page);
        var window = new TabWindow(this, page, index);
        try
        {
            // Reparent the existing TabPage, including the undo stack, results and active jobs.
            tabs.TabPages.Remove(page);
            detached.Add(page, window);
            window.Strip.TabPages.Add(page);
            ActivatedPage();
            window.Show();
            page.Body.Select();
        }
        catch
        {
            detached.Remove(page);
            window.Strip.TabPages.Remove(page);
            window.Dispose();
            if (!tabs.TabPages.Contains(page)) tabs.TabPages.Insert(Math.Min(index, tabs.TabCount), page);
            Present(page);
            throw;
        }
    }

    private void MoveBack(Page page)
    {
        if (!detached.TryGetValue(page, out var window)) return;
        window.Strip.TabPages.Remove(page);
        try { tabs.TabPages.Insert(Math.Min(window.Index, tabs.TabCount), page); }
        catch (Exception error)
        {
            tabs.TabPages.Remove(page);
            window.Strip.TabPages.Add(page);
            MessageBox.Show(window, error.Message, "无法移回选项卡", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        window.Dispose();
        Present(page);
        page.Body.Select();
    }

    private sealed class TabWindow : Form
    {
        private readonly MainForm main;
        private readonly Page page;
        internal readonly TabControl Strip = new()
        {
            Dock = DockStyle.Fill, Padding = new Point(14, 6), ShowToolTips = true, HotTrack = true
        };
        internal readonly int Index;

        internal TabWindow(MainForm main, Page page, int index)
        {
            this.main = main;
            this.page = page;
            Index = index;
            Icon = main.Icon;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(590, 360);
            ClientSize = new Size(980, 650);
            StartPosition = FormStartPosition.CenterScreen;
            page.TextChanged += UpdateTitle;
            UpdateTitle(null, EventArgs.Empty);
            main.ConfigureTabs(Strip);
            var back = PageStyle.Button("移回主窗口", "将此选项卡放回主窗口", PageStyle.Blue);
            var save = PageStyle.Button("保存", "保存查询  Ctrl+S", PageStyle.Green);
            var saveFile = PageStyle.Button("另存为", "另存为 SQL 文件  Ctrl+Shift+S", PageStyle.Blue);
            var locate = PageStyle.Button("在导航窗格中显示", "在主窗口中定位当前对象", PageStyle.Blue);
            back.Click += (_, _) => main.MoveBack(page);
            locate.Click += (_, _) => _ = main.Guard(() => main.RevealAsync(page.Target));
            save.Click += (_, _) => main.Save(page, false);
            saveFile.Click += (_, _) => main.Save(page, true);
            save.Visible = saveFile.Visible = page.Body is QueryPage;
            Controls.AddRange([Strip, PageStyle.Bar(back, save, saveFile, locate)]);
        }

        private void UpdateTitle(object? sender, EventArgs e)
            => Text = $"{page.Text.Replace("&&", "&")}  ·  {PageStyle.Label(page.Db.Profile)} / {page.Target.Schema}";

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys == (Keys.Control | Keys.W)) { main.ClosePage(page); return true; }
            if (page.Body is QueryPage && (keys == (Keys.Control | Keys.S) || keys == (Keys.Control | Keys.Shift | Keys.S)))
            {
                main.Save(page, keys.HasFlag(Keys.Shift));
                return true;
            }
            if (keys == Keys.F5)
            {
                if (page.Body is TablePage table) _ = main.Guard(table.ReloadAsync);
                if (page.Body is DataGridView) _ = main.Guard(() => main.RefreshListAsync(page));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || !main.detached.ContainsKey(page)) return;
            if (e.CloseReason == CloseReason.UserClosing && !main.closing.IsCancellationRequested)
            {
                e.Cancel = true;
                main.BeginInvoke(new Action(() => main.MoveBack(page)));
            }
            else if (!main.CanClose([page])) e.Cancel = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                page.TextChanged -= UpdateTitle;
                main.detached.Remove(page);
            }
            base.Dispose(disposing);
        }
    }
}
