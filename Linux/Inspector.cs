using System.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MyDBConsoleLite;

internal sealed class Inspector : UserControl
{
    private readonly Button info = PageUi.Button("信息", "查看对象属性");
    private readonly Button ddl = PageUi.Button("DDL", "查看创建语句");
    private readonly Button refresh = PageUi.Button("刷新", "刷新当前对象");
    private readonly ContentControl body = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private bool showDdl;
    private DbSession? db;
    private DbObject? obj;
    private CancellationTokenSource? current;

    public Inspector(Action hide)
    {
        var close = PageUi.Button("×", "收起查看面板");
        close.Click += (_, _) => hide();
        Content = PageUi.Rows("Auto,*", PageUi.Bar(PageUi.Label(), info, ddl, refresh, close), body);
        info.Click += (_, _) => { showDdl = false; Reload(); };
        ddl.Click += (_, _) => { showDdl = true; Reload(); };
        refresh.Click += (_, _) => Reload();
        Reload();
    }

    public void Display(DbSession? session, DbObject? table)
    {
        if (db == session && obj == table) return;
        db = session;
        obj = table;
        Reload();
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16), Foreground = PageUi.Muted
    };

    public async void Reload()
    {
        _ = current?.CancelAsync();
        info.Classes.Set("accent", !showDdl);
        ddl.Classes.Set("accent", showDdl);
        info.IsEnabled = ddl.IsEnabled = refresh.IsEnabled = db != null && obj != null;
        if (db == null || obj == null)
        {
            body.Content = Message("请选择表或视图");
            return;
        }
        using var request = new CancellationTokenSource();
        current = request;
        var session = db;
        var table = obj;
        body.Content = Message("正在加载…");
        try
        {
            if (showDdl)
            {
                string sql = await session.DdlAsync(table, request.Token);
                request.Token.ThrowIfCancellationRequested();
                var editor = SqlEditor.Create(session.Profile.Kind, true);
                editor.WordWrap = true;
                editor.ShowLineNumbers = false;
                editor.Text = sql;
                body.Content = editor;
            }
            else
            {
                var data = await session.InfoAsync(table, request.Token);
                request.Token.ThrowIfCancellationRequested();
                var details = new StackPanel { Margin = new Thickness(14) };
                details.Children.Add(PageUi.Label(ProfileLabels.Location(session.Profile, table.Schema)));
                foreach (DataRow row in data.Rows)
                {
                    var key = PageUi.Label($"{row[0]}");
                    key.Margin = new Thickness(4, 12, 4, 2);
                    details.Children.Add(key);
                    details.Children.Add(new SelectableTextBlock
                    {
                        Text = $"{row[1]}", Margin = new Thickness(4, 0),
                        TextWrapping = TextWrapping.Wrap, Foreground = PageUi.Ink
                    });
                }
                body.Content = new ScrollViewer { Content = details };
            }
        }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested) body.Content = Message(error.Message);
        }
        finally { if (current == request) current = null; }
    }
}
