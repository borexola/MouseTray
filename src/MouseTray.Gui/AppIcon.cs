using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MouseTray.Gui;

/// <summary>
/// The app's icon, drawn in code: a mouse seen from above, part filled in green like the tray icon, on a dark
/// rounded tile. One drawing serves the window and the picture files the desktop shows in its app list.
/// </summary>
internal static class AppIcon
{
    public static RenderTargetBitmap Render(int size)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using var context = bitmap.CreateDrawingContext();
        using var scale = context.PushTransform(Matrix.CreateScale(size / 256.0, size / 256.0));

        // Tile.
        var tile = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#343C4E"), 0), new GradientStop(Color.Parse("#141821"), 1) },
        };
        context.DrawRectangle(tile, new Pen(new SolidColorBrush(Colors.White, 0.10), 2), new Rect(9, 9, 238, 238), 58, 58);

        // Mouse body: 112 wide, 172 high, fully rounded.
        var body = new Rect(72, 42, 112, 172);
        const double Stroke = 11;
        var inner = body.Deflate(Stroke + 5);
        var charge = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#5BE38A"), 0), new GradientStop(Color.Parse("#1FA653"), 1) },
        };
        using (context.PushGeometryClip(new RectangleGeometry(inner, inner.Width / 2, inner.Width / 2)))
        {
            double top = inner.Y + inner.Height * 0.36; // about two thirds full
            context.DrawRectangle(charge, null, new Rect(inner.X, top, inner.Width, inner.Bottom - top));
        }
        var ink = new SolidColorBrush(Color.Parse("#F4F6FA"));
        context.DrawRectangle(null, new Pen(ink, Stroke), body, body.Width / 2, body.Width / 2);

        // Wheel.
        context.DrawRectangle(ink, null, new Rect(121, 66, 14, 34), 7, 7);
        return bitmap;
    }

    public static WindowIcon ForWindow()
    {
        using var bitmap = Render(128);
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        stream.Position = 0;
        return new WindowIcon(stream);
    }

    /// <summary>Writes mousetray-48.png, mousetray-256.png and so on into a folder.</summary>
    public static void WriteFiles(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (int size in new[] { 32, 48, 64, 128, 256, 512 })
        {
            using var bitmap = Render(size);
            bitmap.Save(Path.Combine(folder, "mousetray-" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".png"));
        }
    }
}
