using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TranslatePopup;

/// <summary>
/// The app icon, drawn as vectors so the tray and app.ico are sharp at any size:
/// a dark rounded tile with a white "A" and a blue "Я" overlapping it.
/// </summary>
public static class AppIcon
{
    private static Drawing? _drawing;

    public static Drawing Drawing => _drawing ??= Create();

    public static ImageSource Image => new DrawingImage(Drawing);

    private static Drawing Create()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRoundedRectangle(
                new LinearGradientBrush(Color.FromRgb(0x2E, 0x36, 0x44), Color.FromRgb(0x14, 0x19, 0x21), new Point(0, 0), new Point(1, 1)),
                null, new Rect(8, 8, 240, 240), 60, 60);
            Glyph(dc, "A", Brushes.White, new Point(84, 112), 150);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3F, 0x8C, 0xF0)), null, new Point(170, 170), 62, 62);
            Glyph(dc, "Я", Brushes.White, new Point(170, 170), 92);
        }
        group.Freeze();
        return group;
    }

    private static void Glyph(DrawingContext dc, string text, Brush brush, Point center, double size)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush, 1.0);
        var geometry = formatted.BuildGeometry(new Point(0, 0));
        var bounds = geometry.Bounds;
        dc.PushTransform(new TranslateTransform(center.X - bounds.X - bounds.Width / 2, center.Y - bounds.Y - bounds.Height / 2));
        dc.DrawGeometry(brush, null, geometry);
        dc.Pop();
    }

    public static BitmapSource Render(int px)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(px / 256.0, px / 256.0));
            dc.DrawDrawing(Drawing);
        }
        var bitmap = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    public static byte[] Png(int px)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(px)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Writes a multi-size .ico (PNG frames). Run the app with --write-ico &lt;path&gt; to regenerate app.ico.</summary>
    public static void WriteIco(string path, params int[] sizes)
    {
        var frames = Array.ConvertAll(sizes, Png);
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(frames[i].Length);
            w.Write(offset);
            offset += frames[i].Length;
        }
        foreach (var frame in frames)
            w.Write(frame);
    }
}
