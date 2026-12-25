using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;

namespace MyDBConsoleLite;

internal sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
        Resources["ButtonBackgroundPointerOver"] = Brush.Parse("#E4EDF9");
        Resources["ButtonBackgroundPressed"] = Brush.Parse("#D4E6FC");
        Resources["ButtonForegroundDisabled"] = Brush.Parse("#8996AA");
        Styles.Add(new FluentTheme { DensityStyle = DensityStyle.Compact });
        Styles.Add(new StyleInclude(null as Uri)
        {
            Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml")
        });
        Styles.Add(new StyleInclude(null as Uri)
        {
            Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml")
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

internal static class Dialogs
{
    public static async Task AlertAsync(Window owner, string title, string body) =>
        await ShowAsync(owner, title, body, false, null);

    public static async Task<bool> ConfirmAsync(Window owner, string title, string body) =>
        await ShowAsync(owner, title, body, true, null) != null;

    public static Task<string?> PromptAsync(Window owner, string title, string value, bool password = false) =>
        ShowAsync(owner, title, "", true, new TextBox
        {
            Text = value, PasswordChar = password ? '●' : '\0', IsUndoEnabled = !password,
            Watermark = password ? "密码" : "请输入名称"
        });

    private static Task<string?> ShowAsync(Window owner, string title, string body, bool cancel, TextBox? field)
    {
        var dialog = new Window
        {
            Title = title, Width = 450, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var content = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        if (field != null)
        {
            content.Children.Add(field);
            dialog.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
        }
        else content.Children.Add(new ScrollViewer
        {
            MaxHeight = 340, Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap }
        });
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right
        };
        if (cancel)
        {
            var no = new Button { Content = "取消", IsCancel = true };
            no.Click += (_, _) => dialog.Close();
            actions.Children.Add(no);
        }
        var ok = new Button { Content = "确定", IsDefault = !cancel || field != null };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => dialog.Close(field?.Text ?? "");
        actions.Children.Add(ok);
        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog<string?>(owner);
    }
}
