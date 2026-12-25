using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Data;

namespace MyDBConsoleLite;

internal sealed partial class MainWindow
{
    private sealed record DetachedTab(Window Window, TabControl Host, DbSession Session, int Index);
    private readonly Dictionary<TabItem, DetachedTab> detached = [];

    private IEnumerable<TabItem> SessionTabs() => tabs.Items.OfType<TabItem>()
        .Concat(detached.Where(entry => entry.Value.Session == db).Select(entry => entry.Key));

    private IEnumerable<TabItem> AllTabs() => tabs.Items.OfType<TabItem>()
        .Concat(background.Values.SelectMany(w => w.Tabs)).Concat(detached.Keys);

    private DbSession? SessionOf(TabItem tab)
    {
        if (detached.TryGetValue(tab, out var child)) return child.Session;
        if (tabs.Items.Contains(tab)) return db;
        return background.Values.FirstOrDefault(workspace => workspace.Tabs.Contains(tab))?.Session;
    }

    // Count results in every connected workspace. Only idle background table pages
    // can be released; never replay SQL or discard a query result, edit or visible window.
    private void TrimResults()
    {
        if (closed || switching) return;
        long total = 0;
        var candidates = new List<TablePage>();
        foreach (var tab in AllTabs())
        {
            switch (tab.Content)
            {
                case QueryPage query:
                    total += query.ResultBytes;
                    break;
                case TablePage page:
                    total += page.ResultBytes;
                    if (tab != Active && !detached.ContainsKey(tab)) candidates.Add(page);
                    break;
                case DataGrid grid:
                    total += ResultMemory.Estimate(grid.ItemsSource?.OfType<DataRow>().FirstOrDefault()?.Table);
                    break;
            }
        }
        if (total <= ResultMemory.CacheBudget) return;
        foreach (var page in candidates.OrderBy(p => p.LastUsed))
        {
            long bytes = page.ResultBytes;
            if (page.ReleaseCachedData()) total -= bytes;
            if (total <= ResultMemory.CacheBudget) break;
        }
    }

    private bool ActivateSession(DbSession source)
    {
        if (closed || busy || prompting) return false;
        if (db == source) return true;
        if (background.GetValueOrDefault(source.Profile.Id)?.Session != source) return false;
        profiles.SelectedIndex = saved.FindIndex(p => p.Id == source.Profile.Id) + 1;
        return db == source;
    }

    private void FocusTab(TabItem tab)
    {
        if (detached.TryGetValue(tab, out var child))
        {
            if (child.Window.WindowState == WindowState.Minimized) child.Window.WindowState = WindowState.Normal;
            child.Window.Activate();
        }
        else tabs.SelectedItem = tab;
    }

    private ContextMenu TabMenu(TabItem tab)
    {
        MenuItem Command(string title, Func<Task> body)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => { if (SessionOf(tab) != null) Run(body); };
            return item;
        }

        TabItem[] Peers() => (detached.GetValueOrDefault(tab)?.Host ?? tabs).Items.OfType<TabItem>().ToArray();
        var close = Command("关闭", () => CloseTabAsync(tab));
        var others = Command("关闭其他选项卡", () => CloseTabsAsync(Peers().Where(t => t != tab).ToArray()));
        var right = Command("关闭右侧的选项卡", () => CloseTabsAsync(Peers().SkipWhile(t => t != tab).Skip(1).ToArray()));
        var all = Command("全部关闭", () => CloseTabsAsync(Peers()));
        var move = Command("将选项卡移动到新窗口", () =>
        {
            if (detached.TryGetValue(tab, out var child)) child.Window.Close();
            else Detach(tab);
            return Task.CompletedTask;
        });
        var favorite = Command("添加到收藏夹", () => ToggleFavoriteAsync(tab));
        var reveal = Command("在导航窗格中显示", () => RevealAsync(tab));
        var menu = new ContextMenu { Items = { close, others, right, all, move, favorite, reveal } };
        void UpdateMenu()
        {
            var peers = Peers();
            others.IsEnabled = peers.Length > 1;
            right.IsEnabled = peers.LastOrDefault() != tab;
            move.Header = detached.ContainsKey(tab) ? "移回主窗口" : "将选项卡移动到新窗口";
            favorite.Header = Reference(tab) is { } value && store!.Favorites.Contains(value) ? "取消收藏" : "添加到收藏夹";
            reveal.IsEnabled = !busy;
        }
        menu.Opening += (_, _) => UpdateMenu();
        menu.Opened += (_, _) => UpdateMenu();
        return menu;
    }

    private async Task CloseTabsAsync(TabItem[] selection)
    {
        if (selection.Length == 0) return;
        var owner = detached.GetValueOrDefault(selection[0])?.Window ?? this;
        var session = SessionOf(selection[0]);
        int pending = selection.Count(NeedsConfirmation);
        if (pending != 0 && !await Dialogs.ConfirmAsync(owner, "关闭选项卡",
                $"即将关闭 {selection.Length} 个选项卡，其中 {pending} 个有未保存的修改或正在执行的操作。\n\n" +
                "继续将放弃这些修改并请求停止运行中的操作。已执行的数据库修改可能仍然有效。"))
            return;

        if (closed || session == null || owner == this && session != db) return;
        if (Active is { } active && selection.Contains(active)) search.Focus();
        foreach (var tab in selection)
        {
            if (detached.ContainsKey(tab)) CloseDetached(tab);
            else if (tabs.Items.Contains(tab))
            {
                Stop(tab);
                tabs.Items.Remove(tab);
            }
        }
        welcome.IsVisible = tabs.ItemCount == 0;
    }

    private void CloseDetached(TabItem tab)
    {
        if (!detached.Remove(tab, out var child)) return;
        Stop(tab);
        child.Window.Close();
    }

    private void Detach(TabItem tab)
    {
        int index = tabs.Items.IndexOf(tab);
        if (index < 0 || db == null || tab.Tag is not Document doc) return;
        var session = db;
        var host = new TabControl { Background = Brushes.White };
        var window = new Window
        {
            Title = $"{doc.Title}  ·  {ProfileLabels.Location(session.Profile, doc.Schema)}",
            Width = Math.Max(760, tabs.Bounds.Width), Height = Math.Max(520, tabs.Bounds.Height + 50),
            MinWidth = 570, MinHeight = 360, Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var back = PageUi.Button("移回主窗口", "关闭此窗口也会将选项卡移回主窗口", PageUi.Blue);
        back.Click += (_, _) => window.Close();
        var buttons = new List<Control> { back };
        if (tab.Content is QueryPage)
        {
            buttons.Add(Action("保存", "保存到本地查询  Ctrl+S", () => SaveAsync(false, tab)));
            buttons.Add(Action("另存为", "保存为 SQL 文件  Ctrl+Shift+S", () => SaveAsync(true, tab)));
        }
        var context = PageUi.Label();
        ProfileLabels.Set(context, session.Profile, ProfileLabels.Location(session.Profile, doc.Schema));
        var bar = PageUi.Bar(context, buttons.ToArray());
        window.Content = PageUi.Rows("Auto,*", bar, host);
        window.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key == Key.W && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Run(() => CloseTabAsync(tab));
            }
            else if (tab.Content is QueryPage && e.Key == Key.S &&
                     e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
            {
                e.Handled = true;
                Run(() => SaveAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift), tab));
            }
        };
        window.Closed += (_, _) => RestoreTab(tab);
        detached.Add(tab, new DetachedTab(window, host, session, index));
        tabs.Items.Remove(tab);
        welcome.IsVisible = tabs.ItemCount == 0;
        try
        {
            host.Items.Add(tab);
            host.SelectedItem = tab;
            window.Show();
        }
        catch
        {
            RestoreTab(tab);
            throw;
        }
    }

    // Closing the frame returns the live TabItem. Closing the tab itself removes its entry first.
    private void RestoreTab(TabItem tab)
    {
        if (!detached.Remove(tab, out var child) || closed) return;
        child.Host.Items.Remove(tab);
        if (ActivateSession(child.Session) || db == child.Session)
        {
            tabs.Items.Insert(Math.Min(child.Index, tabs.ItemCount), tab);
            tabs.SelectedItem = tab;
            welcome.IsVisible = false;
            Activate();
        }
        else if (background.TryGetValue(child.Session.Profile.Id, out var workspace))
        {
            var pages = workspace.Tabs.ToList();
            int index = Math.Min(child.Index, pages.Count);
            pages.Insert(index, tab);
            // SwitchProfile suppresses SelectionChanged while restoring tabs. Keep the
            // parked schema and inspector in sync with the selected document here.
            var doc = tab.Tag as Document;
            int schema = doc == null ? -1 : Array.IndexOf(workspace.Schemas, doc.Schema);
            if (schema < 0) schema = workspace.Schema;
            background[child.Session.Profile.Id] = workspace with
            {
                Tabs = pages.ToArray(), SelectedTab = index, Inspected = doc?.Table,
                Schema = schema, Catalog = schema == workspace.Schema ? workspace.Catalog : null
            };
            TrimResults();
        }
    }
}
