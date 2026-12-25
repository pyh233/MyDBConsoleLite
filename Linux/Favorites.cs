using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyDBConsoleLite;

internal sealed partial class MainWindow
{
    // Keep references only. A dirty editor must never be serialized as a side effect of starring a tab.
    private Favorite? Reference(TabItem tab)
    {
        if (SessionOf(tab) is not { } session || tab.Tag is not Document doc) return null;
        var id = session.Profile.Id;
        if (doc.Table is { } table)
            return new Favorite(id, doc.Schema, table.IsView ? FavoriteKind.View : FavoriteKind.Table, table.Name);
        if (tab.Content is DataGrid) return new Favorite(id, doc.Schema, FavoriteKind.Tables, "");
        if (doc.SavedName != null && store!.Queries.Any(q =>
                q.Connection == id && q.Schema == doc.Schema && q.Name == doc.SavedName))
            return new Favorite(id, doc.Schema, FavoriteKind.Query, doc.SavedName);
        return null;
    }

    private async Task ToggleFavoriteAsync(TabItem tab)
    {
        if (Reference(tab) is not { } favorite)
        {
            var owner = detached.GetValueOrDefault(tab)?.Window ?? this;
            await Dialogs.AlertAsync(owner, "添加到收藏夹", "请先用 Ctrl+S 将查询保存到本机，再添加到收藏夹。");
            return;
        }
        store!.Toggle(favorite);
        if (category == "收藏夹") RenderFavorites();
        status.Text = store.Favorites.Contains(favorite) ? "已添加到收藏夹" : "已取消收藏";
    }

    private void RenderFavorites()
    {
        if (store == null) return;
        var data = new List<ListBoxItem>();
        var filter = search.Text?.Trim() ?? "";
        foreach (var favorite in store.Favorites)
        {
            var connection = favorite.Connection == Guid.Empty ? "本地示例"
                : saved.FirstOrDefault(p => p.Id == favorite.Connection) is { } p ? ProfileLabels.Name(p) : "已移除的连接";
            string type = favorite.Kind switch
            {
                FavoriteKind.Table => "表", FavoriteKind.View => "视图", FavoriteKind.Query => "查询", _ => "表列表"
            };
            string title = favorite.Kind == FavoriteKind.Tables ? type : $"{type}  ·  {favorite.Name}";
            string location = $"{connection}  /  {favorite.Schema}";
            if (!(title + " " + location).Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var remove = new MenuItem { Header = "取消收藏" };
            remove.Click += (_, _) => Run(() =>
            {
                if (store.Favorites.Contains(favorite)) store.Toggle(favorite);
                RenderItems();
                return Task.CompletedTask;
            });
            var row = new ListBoxItem
            {
                Tag = favorite, Padding = new Thickness(12, 6),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
                        PageUi.Label(location)
                    }
                },
                ContextMenu = new ContextMenu { Items = { remove } }
            };
            ToolTip.SetTip(row, $"{title}\n{location}");
            data.Add(row);
        }
        items.ItemsSource = data;
        status.Text = data.Count > 0 ? $"收藏夹  ·  {data.Count} 项，双击打开"
            : filter == "" ? "收藏夹为空。右键点击表、视图或已保存查询的选项卡即可收藏。" : "没有匹配的收藏。";
    }

    private async Task OpenFavoriteAsync(Favorite favorite)
    {
        if (busy) return;
        int index = saved.FindIndex(p => p.Id == favorite.Connection) + 1;
        if (index == 0 && favorite.Connection != Guid.Empty)
            throw new InvalidOperationException("原连接已移除，请取消这条收藏。");
        profiles.SelectedIndex = index;
        if (db == null) await ChangeConnectionAsync(null);
        if (db == null || db.Profile.Id != favorite.Connection || closed) return;
        if (!await ShowInNavigationAsync(db, favorite.Schema, favorite)) return;
        if (favorite.Kind == FavoriteKind.Tables) await ShowTablesAsync();
        else if (items.SelectedItem is ListBoxItem { Tag: DbObject or SavedQuery }) OpenItem();
    }

    private async Task RevealAsync(TabItem tab)
    {
        if (SessionOf(tab) is not { } session || tab.Tag is not Document doc || !ActivateSession(session)) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        var reference = Reference(tab);
        if (reference?.Kind == FavoriteKind.Tables && tab.Content is DataGrid { SelectedItem: DataRow row })
            reference = reference with { Kind = FavoriteKind.Table, Name = $"{row[0]}" };
        await ShowInNavigationAsync(session, doc.Schema, reference);
    }

    private async Task<bool> ShowInNavigationAsync(DbSession session, string schema, Favorite? target)
    {
        search.Text = "";
        string group = target?.Kind switch
        {
            FavoriteKind.Table or FavoriteKind.Tables => "表",
            FavoriteKind.View => "视图",
            _ => "查询"
        };
        if (schema.Length == 0)
        {
            profiles.Focus();
            status.Text = "已定位到连接  ·  " + session.Profile.Name;
            return false;
        }
        if (!schemas.Items.Contains(schema)) throw new InvalidOperationException($"未找到数据库或模式「{schema}」。");
        category = group;
        switching = true;
        try { schemas.SelectedItem = schema; }
        finally { switching = false; }
        if (catalogSchema == schema) RenderItems();
        else if (!await LoadAsync()) return false;
        if (closed || db != session || Schema != schema || category != group || !string.IsNullOrEmpty(search.Text)) return false;

        if (target == null || target.Kind == FavoriteKind.Tables)
        {
            schemas.Focus();
            status.Text = target == null ? "已定位到当前库的查询列表，未保存的查询仅在编辑器中显示。" : "已定位到表列表。";
            return true;
        }
        var row = items.Items.OfType<ListBoxItem>().FirstOrDefault(item => item.Tag switch
        {
            DbObject table => table.Name == target.Name && table.IsView == (target.Kind == FavoriteKind.View),
            SavedQuery query => query.Name == target.Name && target.Kind == FavoriteKind.Query,
            _ => false
        });
        if (row == null) throw new InvalidOperationException($"未找到「{schema} / {target.Name}」，可能已被删除或重命名。");
        items.SelectedItem = row;
        items.ScrollIntoView(row);
        items.Focus();
        return true;
    }
}
