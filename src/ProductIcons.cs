using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AISwitcher;

internal static class ProductIcons
{
    public static Bitmap Load(AppProfile app, string directory)
    {
        string custom = IconPath(directory, app.Id);
        var bitmap = TryLoad(() => new Bitmap(custom), File.Exists(custom));
        if (bitmap != null) return bitmap;
        if (app.Id == "muse")
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Edge", "User Data", "Default", "Web Applications", "_crx__" + Settings.MuseEdgeAppId, "Muse.ico");
            bitmap = TryLoad(() => { using var icon = new Icon(path, 256, 256); return icon.ToBitmap(); }, File.Exists(path));
            if (bitmap != null) return bitmap;
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AISwitcher.Icons.{app.Id}.png");
        if (stream == null) return Monogram(app);
        using var embedded = new Bitmap(stream);
        return (Bitmap)embedded.Clone();
    }

    private static Bitmap? TryLoad(Func<Bitmap?> load, bool available = true)
    {
        if (!available) return null;
        try
        {
            using var image = load();
            return image == null ? null : new Bitmap(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            return null;
        }
    }

    public static Bitmap? FromWindow(WindowInfo window)
    {
        if (window.StillExists)
        {
            Native.SendMessageTimeout(window.Handle, 0x007F, new IntPtr(1), IntPtr.Zero, 2, 120, out var icon);
            if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(window.Handle, -14);
            if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(window.Handle, -34);
            if (icon != IntPtr.Zero)
            {
                var bitmap = TryLoad(() =>
                {
                    using var borrowed = Icon.FromHandle(icon);
                    return borrowed.ToBitmap();
                });
                if (bitmap != null) return bitmap;
            }
        }
        return TryLoad(() =>
        {
            using var icon = Icon.ExtractAssociatedIcon(window.Path);
            return icon?.ToBitmap();
        }, File.Exists(window.Path));
    }

    public static void Save(string directory, string id, Bitmap icon)
    {
        string path = IconPath(directory, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        icon.Save(path, ImageFormat.Png);
    }

    private static string IconPath(string directory, string id) => Path.Combine(directory, "icons", id + ".png");

    private static Bitmap Monogram(AppProfile app)
    {
        var image = new Bitmap(96, 96);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var accent = DockTheme.Accent(app);
        using var fill = new LinearGradientBrush(new Rectangle(4, 4, 88, 88),
            Color.FromArgb(190, accent), accent, 70f);
        g.FillEllipse(fill, 4, 4, 88, 88);
        string name = string.IsNullOrWhiteSpace(app.Name) ? "?" : app.Name.Trim();
        var mark = System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
        using var font = new Font(DockTheme.FontName, 42, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(mark, font, Brushes.White, new RectangleF(4, 3, 88, 88), format);
        return image;
    }
}
