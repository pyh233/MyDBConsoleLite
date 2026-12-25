using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace MyDBConsoleLite;

// Share the vector paths and pens. Only visible navigation rows need an icon control.
internal sealed class ToolbarIcon(string path, IBrush color)
{
    private readonly StreamGeometry geometry = StreamGeometry.Parse(path);
    private readonly Pen pen = new(color, 1.85, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private sealed class Symbol(ToolbarIcon icon) : Control
    {
        public override void Render(DrawingContext context)
        {
            using var transform = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
            context.DrawGeometry(null, icon.pen, icon.geometry);
        }
    }

    internal Control Make(double size = 16) => new Symbol(this)
    {
        Width = size, Height = size, IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    internal FuncDataTemplate<string> ItemTemplate() => new((name, _) => PageUi.Columns("Auto,*", Make(),
        new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }));

    internal Button Attach(Button button, bool top = false)
    {
        PageUi.Flat(button);
        if (top)
        {
            button.MinWidth = 55;
            button.Foreground = PageUi.Ink;
        }
        button.ContentTemplate = new FuncDataTemplate<string>((label, _) => new StackPanel
        {
            Orientation = top ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = top ? 4 : 5,
            Children =
            {
                Make(top ? 22 : 15),
                new TextBlock { Text = label == "＋ 连接" ? "连接" : label, FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            }
        });
        return button;
    }

    internal static readonly ToolbarIcon Connect = new("M21 12 A9 9 0 1 1 3 12 A9 9 0 1 1 21 12 M12 8 V16 M8 12 H16", PageUi.Green);
    internal static readonly ToolbarIcon Query = new("M13 4 H5 Q3 4 3 6 V19 Q3 21 5 21 H18 Q20 21 20 19 V12 M9 15 L10 11 L19 2 L22 5 L13 14 Z", PageUi.Blue);
    internal static readonly ToolbarIcon Open = new("M2 18 V5 Q2 4 4 4 H9 L12 7 H19 Q21 7 21 9 V10 M2 19 L5 10 H22 L19 20 H3 Z", Brush.Parse("#C4750D"));
    internal static readonly ToolbarIcon Save = new("M8 9 H5 Q3 9 3 11 V19 Q3 21 5 21 H19 Q21 21 21 19 V11 Q21 9 19 9 H16 M12 2 V15 M8 11 L12 15 L16 11", PageUi.Blue);
    internal static readonly ToolbarIcon Copy = new("M8 8 H21 V21 H8 Z M16 5 V3 H3 V16 H5", PageUi.Blue);
    internal static readonly ToolbarIcon Create = new("M13 21 H3 V4 H21 V12 M3 10 H21 M9 10 V21 M18 14 V22 M14 18 H22", PageUi.Green);
    internal static readonly ToolbarIcon Table = new("M3 4 H21 V20 H3 Z M3 10 H21 M3 15 H21 M10 10 V20", PageUi.Blue);
    internal static readonly ToolbarIcon View = new("M2 12 Q12 -3 22 12 Q12 27 2 12 Z M15 12 A3 3 0 1 1 9 12 A3 3 0 1 1 15 12", Brush.Parse("#068583"));
    internal static readonly ToolbarIcon Refresh = new("M20 11 A8 8 0 1 0 19 16 M20 5 V11 H14", PageUi.Blue);
    internal static readonly ToolbarIcon Close = new("M3 4 H21 V20 H3 Z M3 8 H21 M10 12 L14 16 M14 12 L10 16", PageUi.Muted);
    internal static readonly ToolbarIcon Inspect = new("M3 4 H21 V20 H3 Z M14 4 V20 M17 9 H18 M17 13 H18", PageUi.Blue);
    internal static readonly ToolbarIcon Update = new("M21 12 A9 9 0 1 1 3 12 A9 9 0 1 1 21 12 M12 17 V7 M8 11 L12 7 L16 11", Brush.Parse("#7256CE"));
    internal static readonly ToolbarIcon Run = new("M6 4 L20 12 L6 20 Z", Brushes.White);
    internal static readonly ToolbarIcon Stop = new("M5 5 H19 V19 H5 Z", PageUi.Red);
    internal static readonly ToolbarIcon Format = new("M3 5 H21 M8 10 H19 M8 15 H16 M3 20 H21", PageUi.Blue);
    internal static readonly ToolbarIcon Plan = new("M9 3 H15 V9 H9 Z M12 9 V13 M5 16 V13 H19 V16 M2 16 H8 V21 H2 Z M16 16 H22 V21 H16 Z", PageUi.Blue);
    internal static readonly ToolbarIcon History = new("M3 11 A9 9 0 1 1 4 16 M3 5 V11 H9 M12 7 V12 L15 14", PageUi.Muted);
    internal static readonly ToolbarIcon Find = new("M17 10 A7 7 0 1 1 3 10 A7 7 0 1 1 17 10 M15 15 L21 21", PageUi.Muted);
    internal static readonly ToolbarIcon Export = new("M6 10 H3 V21 H21 V10 H18 M12 15 V2 M7 7 L12 2 L17 7", PageUi.Blue);
}
