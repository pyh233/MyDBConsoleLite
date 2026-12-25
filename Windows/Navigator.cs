namespace MyDBConsoleLite;

internal sealed partial class MainForm
{
    private TreeNode Root(Guid id, string title)
    {
        var node = tree.Nodes.Add(id.ToString(), title);
        ObjectTree.Decorate(node, Glyph.Offline);
        node.Tag = new Target(id);
        node.ToolTipText = id == Guid.Empty ? "内存中的 SQLite 示例，断开后重置" : "双击连接，右键管理";
        node.ForeColor = PageStyle.Muted;
        return node;
    }

    private TreeNode? SchemaNode(Guid id, string schema) =>
        tree.Nodes[id.ToString()]?.Nodes.Cast<TreeNode>().FirstOrDefault(n => (n.Tag as Target)?.Schema == schema);

    private void ConfigureTree()
    {
        tree.AfterSelect += (_, e) => FocusTarget(e.Node?.Tag as Target);
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Node is { Level: 1, Tag: Target t } node && !objects.ContainsKey((t.Id, t.Schema)))
                _ = Guard(() => LoadSchemaAsync(node));
        };
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Node?.Tag is not Target t) return;
            tree.SelectedNode = e.Node;
            FocusTarget(t);
            if (e.Button == MouseButtons.Right) Context(e.Node, t, e.Location);
        };
        tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Node != null) OpenNode(e.Node);
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && tree.SelectedNode != null)
            {
                e.SuppressKeyPress = true;
                OpenNode(tree.SelectedNode);
            }
        };
    }

    private async Task ManageAsync(Guid id, Func<Task> action)
    {
        if (!opening.Add(id)) return;
        try { await Guard(action); }
        finally { opening.Remove(id); }
    }

    private void Context(TreeNode node, Target t, Point point)
    {
        var menu = new ContextMenuStrip();
        menu.Closed += (_, _) => menu.Dispose();
        void Item(string label, Action handler) => menu.Items.Add(label, null, (_, _) => handler());
        if (node.Level == 0)
        {
            if (opening.Contains(t.Id)) { menu.Dispose(); return; }
            var entry = store.Entries.FirstOrDefault(x => x.Profile.Id == t.Id);
            if (sessions.ContainsKey(t.Id))
            {
                Item("刷新数据库列表", () => _ = ManageAsync(t.Id, () => ReadSchemasAsync(node, sessions[t.Id])));
                Item("断开连接", () => _ = ManageAsync(t.Id, () => DisconnectAsync(node)));
            }
            else Item("连接", () => _ = Guard(() => ConnectAsync(node)));
            if (entry != null)
            {
                Item("编辑连接…", () => _ = ManageAsync(t.Id, () => EditAsync(entry)));
                Item("移除连接…", () => _ = ManageAsync(t.Id, () => RemoveAsync(node, entry)));
            }
        }
        else
        {
            Item("打开", () => OpenNode(node));
            Item("新建查询", () => NewQuery());
            if (sessions.TryGetValue(t.Id, out var session) && !session.Profile.ReadOnly)
            {
                Item("新建表…", () => _ = Guard(() => DesignAsync(null)));
                if (t.Object is { IsView: false } table)
                {
                    Item("设计表…", () => _ = Guard(() => DesignAsync(table)));
                    Item("创建索引…", () => _ = Guard(() => CreateIndexAsync(session, table)));
                }
            }
            if (t.Object != null && sessions.TryGetValue(t.Id, out var db))
            {
                Item("生成 SELECT", () => AddQuery(db, t.Schema, db.Profile.Kind == DbKind.SqlServer
                    ? $"SELECT TOP (100) * FROM {db.Qualified(t.Object)};"
                    : $"SELECT * FROM {db.Qualified(t.Object)} LIMIT 100;"));
                Item("查看信息和 DDL", () => { if (area.Panel2Collapsed) ToggleInspector(); });
            }
            if (t.Query != null) Item("删除已保存的查询…", () => DeleteQuery(t));
            Item("刷新对象列表", () => _ = Guard(() => RefreshSchemaAsync(t)));
        }
        menu.Show(tree, point);
    }

    private void OpenNode(TreeNode node)
    {
        if (node.Tag is not Target t) return;
        if (node.Level == 0)
        {
            if (!sessions.ContainsKey(t.Id)) _ = Guard(() => ConnectAsync(node));
            else if (node.Nodes.Count == 0) _ = ManageAsync(t.Id, () => ReadSchemasAsync(node, sessions[t.Id]));
            else node.Expand();
            return;
        }
        if (t.Object != null) _ = Guard(() => OpenObjectAsync(t));
        else if (t.Query != null) OpenQuery(t);
        else
        {
            node.Expand();
            FocusTarget(t);
            Browse(t.Group.Length == 0 ? "表" : t.Group);
        }
    }

    private async Task ConnectAsync(TreeNode root)
    {
        if (root.Tag is not Target t || sessions.ContainsKey(t.Id) || !opening.Add(t.Id)) return;
        try
        {
            DbSession db;
            if (t.Id == Guid.Empty) db = await DbSession.DemoAsync(closing.Token);
            else
            {
                var entry = store.Entries.First(e => e.Profile.Id == t.Id);
                var profile = entry.Profile;
                string? password = profile.Kind == DbKind.SQLite ? "" : entry.Password() ??
                    ConnectionDialog.Prompt(this, $"密码  ·  {profile.User} @ {profile.Host}", secret: true);
                if (password == null) return;
                status.Text = $"正在连接 {profile.Name}…";
                db = await DbSession.OpenAsync(profile, password, closing.Token);
            }
            if (closing.IsCancellationRequested) { await db.DisposeAsync(); return; }
            sessions.Add(t.Id, db);
            await ReadSchemasAsync(root, db);
        }
        catch
        {
            if (!closing.IsCancellationRequested && !sessions.ContainsKey(t.Id)) FocusTarget(null);
            throw;
        }
        finally { opening.Remove(t.Id); }
    }

    private async Task ReadSchemasAsync(TreeNode root, DbSession db)
    {
        var p = db.Profile;
        if (!loading.Add(root)) return;
        try
        {
            var schemas = await db.SchemasAsync(closing.Token);
            if (sessions.GetValueOrDefault(p.Id) != db || closing.IsCancellationRequested) return;
            ObjectTree.Decorate(root, Glyph.Server);
            root.ForeColor = PageStyle.Tint(p, PageStyle.Green);
            ResetRoot(root, p.Id);
            foreach (string schema in schemas)
            {
                var node = root.Nodes.Add(schema);
                ObjectTree.Decorate(node, Glyph.Database);
                node.Tag = new Target(p.Id, schema);
                node.Nodes.Add("正在读取…");
            }
            root.Expand();
            if (root.Nodes.Count == 0)
            {
                FocusTarget((Target)root.Tag!);
                status.Text = "已连接，但未发现可访问的数据库或架构。";
                return;
            }
            if (p.Kind == DbKind.MySql && p.Database.Length == 0 && schemas.Count > 1)
            {
                tree.SelectedNode = root;
                FocusTarget((Target)root.Tag!);
                status.Text = "已连接，双击数据库查看表和视图。";
                return;
            }
            var first = root.Nodes[0];
            tree.SelectedNode = first;
            await LoadSchemaAsync(first);
            if (first.TreeView == null || closing.IsCancellationRequested) return;
            first.Expand();
            if (first.Nodes.Count > 0) first.Nodes[0].Expand();
            if (p.Id == Guid.Empty && !AllPages.Any() && tree.SelectedNode == first)
            {
                var page = AddQuery(db, schemas[0], """
                    SELECT order_no AS 订单号, name AS 客户, city AS 城市,
                           status AS 状态, amount AS 金额, created_at AS 下单时间
                    FROM order_details
                    ORDER BY created_at DESC
                    LIMIT 100;
                    """, "示例查询");
                _ = page.RunAsync();
            }
        }
        catch
        {
            if (root.Nodes.Count == 0 && sessions.GetValueOrDefault(p.Id) == db)
            {
                sessions.Remove(p.Id);
                ObjectTree.Decorate(root, Glyph.Offline);
                root.ForeColor = PageStyle.Tint(db.Profile, PageStyle.Muted);
                await db.DisposeAsync();
            }
            throw;
        }
        finally { loading.Remove(root); }
    }

    private readonly Dictionary<TreeNode, (Task Read, CancellationTokenSource Source)> schemaLoads = [];

    private async Task LoadSchemaAsync(TreeNode node)
    {
        if (schemaLoads.TryGetValue(node, out var pending)) { await pending.Read; return; }
        if (node.Tag is not Target t || !sessions.TryGetValue(t.Id, out var db)) return;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        var task = ReadObjectsAsync(node, t, db, source.Token);
        schemaLoads.Add(node, (task, source));
        try { await task; }
        finally { schemaLoads.Remove(node); }
    }

    private async Task ReadObjectsAsync(TreeNode node, Target t, DbSession db, CancellationToken token)
    {
        try
        {
            var list = await db.ObjectsAsync(t.Schema, token);
            if (node.TreeView == null || token.IsCancellationRequested || sessions.GetValueOrDefault(t.Id) != db) return;
            objects[(t.Id, t.Schema)] = list;
            FillSchema(node, list);
        }
        catch
        {
            if (node.TreeView != null && !objects.ContainsKey((t.Id, t.Schema)))
            {
                node.Nodes.Clear();
                node.Nodes.Add("读取失败，折叠后展开可重试");
            }
            throw;
        }
    }

    private void FillSchema(TreeNode node, List<DbObject> list)
    {
        if (node.Tag is not Target schema) return;
        string filter = search.Text.Trim();
        bool Matches(string value) => value.Contains(filter, StringComparison.OrdinalIgnoreCase);
        tree.BeginUpdate();
        try
        {
            var expanded = node.Nodes.Cast<TreeNode>().Where(n => n.IsExpanded).Select(n => n.Name).ToHashSet();
            node.Nodes.Clear();
            foreach (string label in new[] { "表", "视图", "查询" })
            {
                var folder = node.Nodes.Add(label, label);
                var group = schema with { Group = label };
                folder.Tag = group;
                ObjectTree.Decorate(folder, label switch
                {
                    "视图" => Glyph.Views, "查询" => Glyph.Queries, _ => Glyph.Folder
                });
                if (label == "查询")
                {
                    foreach (var q in Saved(schema).Where(q => Matches(q.Name)))
                    {
                        var item = folder.Nodes.Add(q.Name);
                        ObjectTree.Decorate(item, Glyph.Query);
                        item.Tag = group with { Query = q.Name };
                    }
                }
                else
                {
                    foreach (var obj in list.Where(o => o.IsView == (label == "视图") && (Matches(o.Name) || Matches(o.Comment))))
                    {
                        var item = folder.Nodes.Add(obj.Name);
                        ObjectTree.Decorate(item, obj.IsView ? Glyph.View : Glyph.Table);
                        item.ToolTipText = obj.Comment.Length > 0 ? obj.Name + "\n" + obj.Comment : obj.Name;
                        item.Tag = group with { Object = obj };
                    }
                }
                folder.Text = $"{label}  ({folder.Nodes.Count})";
                if (expanded.Contains(label) || filter.Length > 0) folder.Expand();
            }
        }
        finally { tree.EndUpdate(); }
    }

    private async Task EditAsync(Entry? entry)
    {
        var root = entry == null ? null : tree.Nodes[entry.Profile.Id.ToString()];
        using var dialog = new ConnectionDialog(entry);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Session is not { } db || dialog.Result is not { } next) return;
        try
        {
            if (root != null && !await DisconnectAsync(root)) return;
            if (closing.IsCancellationRequested) return;
            store.Save(next);
            root ??= Root(next.Profile.Id, next.Profile.Name);
            root.Text = PageStyle.Label(next.Profile);
            sessions.Add(next.Profile.Id, db);
            await ReadSchemasAsync(root, db);
        }
        finally { if (sessions.GetValueOrDefault(db.Profile.Id) != db) await db.DisposeAsync(); }
    }

    private void ResetRoot(TreeNode root, Guid id)
    {
        foreach (TreeNode schema in root.Nodes)
            if (schemaLoads.TryGetValue(schema, out var pending)) _ = pending.Source.CancelAsync();
        root.Nodes.Clear();
        foreach (var key in objects.Keys.Where(k => k.Item1 == id).ToArray()) objects.Remove(key);
    }

    private async Task<bool> DisconnectAsync(TreeNode root)
    {
        if (root.Tag is not Target t || !sessions.TryGetValue(t.Id, out var db)) return true;
        var pages = AllPages.Where(p => p.Target.Id == t.Id).ToArray();
        if (!CanClose(pages)) return false;
        foreach (var page in pages) RemovePage(page);
        sessions.Remove(t.Id);
        ResetRoot(root, t.Id);
        ObjectTree.Decorate(root, Glyph.Offline);
        root.ForeColor = PageStyle.Tint(db.Profile, PageStyle.Muted);
        if (current?.Id == t.Id) FocusTarget(null);
        await db.DisposeAsync();
        return true;
    }

    private async Task RemoveAsync(TreeNode root, Entry entry)
    {
        if (MessageBox.Show(this, $"移除连接“{entry.Profile.Name}”及其本地保存的查询和收藏？数据库文件和服务器数据将保留。",
            "移除连接", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!await DisconnectAsync(root)) return;
        if (closing.IsCancellationRequested) return;
        store.Remove(entry.Profile.Id);
        root.Remove();
    }
}
