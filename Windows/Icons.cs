using System.Drawing.Drawing2D;

namespace MyDBConsoleLite;

internal enum Glyph
{
    None, Connect, NewQuery, Open, Save, Star, Table, View, Query, AddTable, Design, History,
    Refresh, Inspector, More, Run, Stop, Explain, Format, Search, Export, Import, Server,
    Offline, Database, Folder, Views, Queries, Add, Edit, Copy, Delete, Filter
}

// Original 24-unit line drawings. One shared bitmap per glyph, never one per row or tab.
internal static class Icons
{
    private static readonly Dictionary<Glyph, Bitmap> images = [];

    internal static Bitmap Get(Glyph icon)
    {
        if (images.TryGetValue(icon, out var existing)) return existing;
        var color = icon switch
        {
            Glyph.Connect or Glyph.AddTable or Glyph.Server or Glyph.Add => PageStyle.Green,
            Glyph.View or Glyph.Views or Glyph.Import => Color.FromArgb(7, 134, 138),
            Glyph.Open or Glyph.Star => Color.FromArgb(201, 121, 13),
            Glyph.Queries or Glyph.Query or Glyph.History or Glyph.Explain => Color.FromArgb(111, 83, 193),
            Glyph.Stop or Glyph.Delete => PageStyle.Red,
            Glyph.Search or Glyph.Offline or Glyph.More => PageStyle.Muted,
            Glyph.Run => Color.White,
            _ => PageStyle.Blue
        };
        var image = new Bitmap(48, 48);
        using var g = Graphics.FromImage(image);
        g.ScaleTransform(2, 2);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.85f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new SolidBrush(color);
        void Line(params int[] xy)
        {
            var points = new Point[xy.Length / 2];
            for (int i = 0; i < points.Length; ++i) points[i] = new Point(xy[i * 2], xy[i * 2 + 1]);
            g.DrawLines(pen, points);
        }
        void Box(int x, int y, int w, int h) => g.DrawRoundedRectangle(pen, new Rectangle(x, y, w, h), new Size(2, 2));
        void Oval(int x, int y, int w, int h) => g.DrawEllipse(pen, x, y, w, h);
        void Plus(int x, int y) { Line(x - 4, y, x + 4, y); Line(x, y - 4, x, y + 4); }
        void Sheet()
        {
            Line(14,2, 5,2, 5,22, 20,22, 20,8, 14,2, 14,8, 20,8);
            Line(9,12, 16,12); Line(9,16, 14,16);
        }
        switch (icon)
        {
            case Glyph.Connect:
                Oval(2,2,20,20); Plus(12,12); break;
            case Glyph.NewQuery:
                Line(12,5, 4,5, 4,21, 20,21, 20,13);
                Line(9,16, 10,12, 19,3, 22,6, 13,15, 9,16); Line(17,5, 20,8); break;
            case Glyph.Open: case Glyph.Folder: case Glyph.Views: case Glyph.Queries:
                Line(2,8, 2,4, 9,4, 12,7, 21,7, 21,20, 2,20, 2,8); Line(2,10, 21,10); break;
            case Glyph.Save:
                Line(3,3, 17,3, 21,7, 21,21, 3,21, 3,3); Line(8,3, 8,9, 15,9, 15,3); Line(7,21, 7,14, 17,14, 17,21); break;
            case Glyph.Star:
                Line(12,2, 15,9, 22,9, 17,14, 18,21, 12,18, 6,21, 7,14, 2,9, 9,9, 12,2); break;
            case Glyph.Table:
                Box(2,4,20,16); Line(2,10, 22,10); Line(2,15, 22,15); Line(9,4, 9,20); break;
            case Glyph.View:
                Box(3,3,14,13); Box(8,8,13,13); break;
            case Glyph.Query: Sheet(); break;
            case Glyph.AddTable:
                Line(18,11, 18,4, 2,4, 2,18, 11,18); Line(2,9, 18,9); Line(8,4, 8,18); Plus(17,17); break;
            case Glyph.Design:
                Line(19,7, 19,4, 2,4, 2,19, 8,19); Line(2,9, 14,9); Line(8,4, 8,14);
                Line(11,21, 12,17, 19,10, 22,13, 15,20, 11,21); break;
            case Glyph.History:
                g.DrawArc(pen, 3,3,18,18, 175,335); Line(2,6, 3,12, 8,10); Line(12,7, 12,12, 16,14); break;
            case Glyph.Refresh:
                g.DrawArc(pen, 3,3,18,18, 10,310); Line(19,2, 19,7, 14,7); break;
            case Glyph.Inspector:
                Box(2,4,20,16); Line(15,4, 15,20); Line(18,9, 19,9); Line(18,13, 19,13); break;
            case Glyph.More:
                for (int x = 3; x <= 19; x += 8) g.FillEllipse(fill, x,10,4,4); break;
            case Glyph.Run:
                g.FillPolygon(fill, new Point[] { new(6,3), new(21,12), new(6,21) }); break;
            case Glyph.Stop:
                g.FillRoundedRectangle(fill, new Rectangle(5,5,14,14), new Size(2,2)); break;
            case Glyph.Explain:
                Box(8,2,8,6); Line(12,8, 12,12); Line(5,15, 5,12, 19,12, 19,15); Box(2,15,6,6); Box(16,15,6,6); break;
            case Glyph.Format:
                Line(3,4, 21,4); Line(9,9, 21,9); Line(9,15, 18,15); Line(3,20, 21,20); Line(3,9, 6,12, 3,15); break;
            case Glyph.Search:
                Oval(3,3,13,13); Line(15,15, 21,21); break;
            case Glyph.Export: case Glyph.Import:
                Line(4,12, 4,21, 20,21, 20,12); Line(12,2, 12,15);
                if (icon == Glyph.Export) Line(7,7, 12,2, 17,7); else Line(7,10, 12,15, 17,10);
                break;
            case Glyph.Server: case Glyph.Offline:
                Box(2,3,20,7); Box(2,14,20,7); Line(6,6, 7,6); Line(6,17, 7,17); break;
            case Glyph.Database:
                Oval(4,2,16,6); Line(4,5, 4,18); Line(20,5, 20,18);
                g.DrawArc(pen, 4,8,16,6, 0,180); g.DrawArc(pen, 4,15,16,6, 0,180); break;
            case Glyph.Add: Plus(12,12); Oval(2,2,20,20); break;
            case Glyph.Edit:
                Line(4,20, 5,15, 17,3, 21,7, 9,19, 4,20); Line(14,6, 18,10); break;
            case Glyph.Copy:
                Box(8,8,13,13); Line(4,16, 3,16, 3,3, 16,3, 16,4); break;
            case Glyph.Delete:
                Line(3,6, 21,6); Line(6,6, 7,21, 17,21, 18,6); Line(9,6, 9,3, 15,3, 15,6); Line(10,10, 10,17); Line(14,10, 14,17); break;
            case Glyph.Filter:
                Line(2,4, 22,4, 14,13, 14,19, 10,21, 10,13, 2,4); break;
        }
        return images[icon] = image;
    }
}
