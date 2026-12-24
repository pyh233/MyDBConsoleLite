namespace MyDBConsoleLite;

internal sealed partial class MainForm
{
    private static Favorite? Reference(Page page)
    {
        var t = page.Target;
        if (page.Body is QueryPage && t.Query == null && page.FilePath == null) return null;
        return new Favorite(t.Id, t.Schema, t.Group, t.Object?.Name ?? t.Query, page.FilePath);
    }

    private void SetFavorite(Favorite favorite, bool enabled)
    {
        try
        {
            store.SetFavorite(favorite, enabled);
            status.Text = enabled ? "已添加到收藏夹。只保存位置，不保存编辑内容。" : "已取消收藏";
        }
        catch (Exception e) { Warn(e.Message); }
    }

    private string Caption(Favorite favorite)
    {
        string connection = favorite.Connection == Guid.Empty ? "本地示例" :
            store.Entries.FirstOrDefault(e => e.Profile.Id == favorite.Connection)?.Profile.Name ?? "未知连接";
        string caption = favorite.FilePath != null ? Path.GetFileName(favorite.FilePath) :
            favorite.Item == null ? favorite.Group : $"{favorite.Group} · {favorite.Item}";
        return $"{connection} / {favorite.Schema} / {caption}".Replace("&", "&&");
    }

    private ToolStripDropDownButton FavoriteMenu()
    {
        var menu = new ToolStripDropDownButton("★ 收藏夹")
        {
            ForeColor = PageStyle.Blue, ToolTipText = "打开已收藏的表、视图或查询",
            DisplayStyle = ToolStripItemDisplayStyle.Text, Padding = new Padding(6, 2, 6, 2)
        };
        menu.DropDownItems.Add("尚无收藏");
        menu.DropDownOpening += (_, _) =>
        {
            foreach (var item in menu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
            menu.DropDownItems.Clear();
            if (store.Favorites.Count == 0)
            {
                menu.DropDownItems.Add("右键单击选项卡可添加收藏").Enabled = false;
                return;
            }
            var remove = new ToolStripMenuItem("取消收藏");
            foreach (var favorite in store.Favorites)
            {
                var name = Caption(favorite);
                var item = menu.DropDownItems.Add(name, null, (_, _) => _ = Guard(() => OpenFavoriteAsync(favorite)));
                item.ToolTipText = favorite.FilePath ?? name;
                remove.DropDownItems.Add(name, null, (_, _) => SetFavorite(favorite, false));
            }
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(remove);
        };
        return menu;
    }

    private async Task OpenFavoriteAsync(Favorite favorite)
    {
        if (AllPages.FirstOrDefault(page => Reference(page) == favorite) is { } existing)
        {
            Present(existing);
            return;
        }
        var root = tree.Nodes[favorite.Connection.ToString()]
            ?? throw new InvalidOperationException("收藏的连接已移除。");
        if (!sessions.ContainsKey(favorite.Connection)) await ConnectAsync(root);
        if (closing.IsCancellationRequested || !sessions.TryGetValue(favorite.Connection, out var db)) return;
        var t = new Target(favorite.Connection, favorite.Schema, favorite.Group);
        if (favorite.Item != null)
            t = favorite.Group == "查询" ? t with { Query = favorite.Item }
                : t with { Object = new DbObject(t.Schema, favorite.Item, favorite.Group == "视图", "") };
        var found = await RevealAsync(t);
        if (found == null || closing.IsCancellationRequested || sessions.GetValueOrDefault(t.Id) != db) return;
        if (favorite.FilePath != null) OpenFile(db, t.Schema, favorite.FilePath);
        else if (found.Object != null) await OpenObjectAsync(found);
        else if (found.Query != null) OpenQuery(found);
        else Browse(favorite.Group);
    }

    // Resolve by name rather than retaining TreeNodes across filters, refreshes or reconnects.
    private async Task<Target?> RevealAsync(Target t)
    {
        if (!sessions.TryGetValue(t.Id, out var db) || tree.Nodes[t.Id.ToString()] is not { } root) return null;
        BringForward(this);
        void SelectNode(TreeNode node)
        {
            tree.SelectedNode = node;
            node.EnsureVisible();
            tree.Focus();
            FocusTarget(node.Tag as Target);
        }

        root.Expand();
        var schema = SchemaNode(t.Id, t.Schema);
        if (schema == null)
        {
            SelectNode(root);
            throw new InvalidOperationException("当前连接中找不到这个数据库或架构，请刷新数据库列表。");
        }
        if (!objects.ContainsKey((t.Id, t.Schema)) || schemaLoads.ContainsKey(schema)) await LoadSchemaAsync(schema);
        if (closing.IsCancellationRequested || schema.TreeView != tree || sessions.GetValueOrDefault(t.Id) != db) return null;
        TreeNode? Find()
        {
            var group = schema.Nodes[t.Group];
            if (group == null || t.Object == null && t.Query == null) return group;
            return group.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag is Target item &&
                (t.Object != null ? item.Object?.Name == t.Object.Name : item.Query == t.Query));
        }
        if (Find() == null && search.Text.Length != 0) search.Clear();
        if (Find() == null && t.Object != null) await LoadSchemaAsync(schema);
        if (closing.IsCancellationRequested || schema.TreeView != tree || sessions.GetValueOrDefault(t.Id) != db) return null;
        schema.Expand();
        if (Find() is not { } node)
        {
            SelectNode(schema.Nodes[t.Group] ?? schema);
            throw new InvalidOperationException("未找到目标表、视图或已保存的查询，它可能已更名或移除。");
        }
        node.Parent?.Expand();
        SelectNode(node);
        return node.Tag as Target;
    }
}
