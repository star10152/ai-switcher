using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace AISwitcher;

internal static class DockTheme
{
    public const string FontName = "Microsoft YaHei UI";

    /// <summary>当前是否使用深色配色。由 <see cref="Apply"/> 设置，切换时各项颜色全部随之更新。</summary>
    public static bool Dark { get; private set; }

    public static Color Fog { get; private set; }
    public static Color Ink { get; private set; }
    public static Color Muted { get; private set; }
    public static Color Blue { get; private set; }
    public static Color Green { get; private set; }
    public static Color Amber { get; private set; }

    public static Color Divider { get; private set; }
    public static Color DividerHighlight { get; private set; }

    public static Color CardFill { get; private set; }
    public static Color CardFillOffline { get; private set; }
    public static Color CardFillHover { get; private set; }
    public static Color CardFillPressed { get; private set; }
    public static Color CardFillCurrent { get; private set; }
    public static Color CardFillDrop { get; private set; }
    public static Color CardStroke { get; private set; }
    public static Color CardStrokeOffline { get; private set; }
    public static Color CardStrokeHover { get; private set; }
    public static Color ShadowNear { get; private set; }
    public static Color ShadowFar { get; private set; }
    public static Color OfflineInk { get; private set; }

    public static Color ToolInk { get; private set; }
    public static Color ToolInkIdle { get; private set; }
    public static Color ToolFillHover { get; private set; }
    public static Color ToolFillActive { get; private set; }
    public static Color ToolFillPressed { get; private set; }

    public static Color TipFill { get; private set; }
    public static Color TipBorder { get; private set; }
    public static Color TipShadow { get; private set; }

    /// <summary>深色主题下给深色字标铺的浅色底板色。</summary>
    public static Color IconPlate { get; private set; }

    static DockTheme() => Apply(false);

    public static void Apply(bool dark)
    {
        Dark = dark;
        if (dark)
        {
            Fog = Color.FromArgb(24, 28, 35);
            Ink = Color.FromArgb(228, 234, 243);
            Muted = Color.FromArgb(140, 152, 170);
            OfflineInk = Color.FromArgb(112, 124, 142);
            Blue = Color.FromArgb(126, 172, 255);
            Green = Color.FromArgb(88, 206, 158);
            Amber = Color.FromArgb(238, 186, 96);

            Divider = Color.FromArgb(38, 43, 52);
            DividerHighlight = Color.FromArgb(58, 66, 80);

            CardFill = Color.FromArgb(38, 43, 52);
            CardFillOffline = Color.FromArgb(32, 36, 44);
            CardFillHover = Color.FromArgb(47, 53, 64);
            CardFillPressed = Color.FromArgb(53, 60, 72);
            CardFillCurrent = Color.FromArgb(45, 51, 62);
            CardFillDrop = Color.FromArgb(40, 52, 70);
            CardStroke = Color.FromArgb(58, 66, 80);
            CardStrokeOffline = Color.FromArgb(46, 53, 64);
            CardStrokeHover = Color.FromArgb(86, 97, 114);
            ShadowNear = Color.FromArgb(34, 0, 0, 0);
            ShadowFar = Color.FromArgb(22, 0, 0, 0);

            ToolInk = Color.FromArgb(198, 210, 228);
            ToolInkIdle = Color.FromArgb(126, 139, 158);
            ToolFillHover = Color.FromArgb(48, 55, 67);
            ToolFillActive = Color.FromArgb(36, 62, 104);
            ToolFillPressed = Color.FromArgb(56, 64, 78);

            TipFill = Color.FromArgb(48, 54, 66);
            TipBorder = Color.FromArgb(74, 84, 101);
            TipShadow = Color.FromArgb(70, 0, 0, 0);
            IconPlate = Color.FromArgb(236, 241, 248);
        }
        else
        {
            Fog = Color.FromArgb(236, 240, 247);
            Ink = Color.FromArgb(35, 49, 67);
            Muted = Color.FromArgb(100, 115, 135);
            OfflineInk = Color.FromArgb(130, 143, 161);
            Blue = Color.FromArgb(53, 108, 207);
            Green = Color.FromArgb(13, 142, 99);
            Amber = Color.FromArgb(170, 106, 16);

            Divider = Color.FromArgb(225, 231, 240);
            DividerHighlight = Color.FromArgb(252, 253, 255);

            CardFill = Color.FromArgb(248, 250, 253);
            CardFillOffline = Color.FromArgb(241, 244, 249);
            CardFillHover = Color.FromArgb(252, 253, 255);
            CardFillPressed = Color.FromArgb(228, 236, 249);
            CardFillCurrent = Color.White;
            CardFillDrop = Color.FromArgb(231, 240, 255);
            CardStroke = Color.FromArgb(212, 221, 234);
            CardStrokeOffline = Color.FromArgb(223, 229, 239);
            CardStrokeHover = Color.FromArgb(186, 200, 222);
            ShadowNear = Color.FromArgb(20, 28, 49, 88);
            ShadowFar = Color.FromArgb(12, 28, 49, 88);

            ToolInk = Color.FromArgb(83, 101, 125);
            ToolInkIdle = Color.FromArgb(139, 152, 169);
            ToolFillHover = Color.FromArgb(233, 238, 247);
            ToolFillActive = Color.FromArgb(226, 236, 255);
            ToolFillPressed = Color.FromArgb(224, 233, 250);

            TipFill = Color.FromArgb(250, 252, 255);
            TipBorder = Color.FromArgb(204, 216, 234);
            TipShadow = Color.FromArgb(10, 25, 39, 61);
            IconPlate = Color.Transparent;
        }
    }

    /// <summary>读取系统「应用模式」是否深色。</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>主题偏好：auto 跟随系统，light / dark 强制。</summary>
    public static bool Resolve(string? preference) => preference switch
    {
        "dark" => true,
        "light" => false,
        _ => SystemPrefersDark()
    };

    public static (Color Glow, Color Ink, Color Tint) ActivityColors(ActivityState state) => state switch
    {
        ActivityState.Working => (Dark ? Color.FromArgb(74, 152, 240) : Color.FromArgb(61, 144, 237), Blue,
            Dark ? Color.FromArgb(31, 41, 56) : Color.FromArgb(244, 249, 255)),
        ActivityState.Waiting => (Color.FromArgb(213, 141, 23), Amber,
            Dark ? Color.FromArgb(50, 43, 29) : Color.FromArgb(255, 249, 238)),
        ActivityState.Failed => (Color.FromArgb(220, 65, 72), Dark ? Color.FromArgb(255, 148, 152) : Color.FromArgb(190, 51, 55),
            Dark ? Color.FromArgb(57, 35, 37) : Color.FromArgb(255, 246, 247)),
        ActivityState.CompletedUnread => (Color.FromArgb(22, 166, 111), Green,
            Dark ? Color.FromArgb(31, 47, 41) : Color.FromArgb(242, 252, 247)),
        _ => default
    };

    public static void DrawGlow(Graphics graphics, RectangleF card, float radius, Color color, float pulse)
    {
        float reach = 4.1f + pulse * 0.4f;
        float strength = 0.83f + pulse * 0.47f;
        ReadOnlySpan<int> alphas = [10, 27, 42, 66];
        for (int layer = 0; layer < alphas.Length; layer++)
        {
            float spread = reach * (alphas.Length - layer) / alphas.Length;
            int alpha = (int)Math.Round(alphas[layer] * strength);
            Fill(graphics, RectangleF.Inflate(card, spread, spread), radius + spread, Color.FromArgb(alpha, color));
        }
    }

    public static Color Accent(AppProfile app) => TryColor(app.ThemeColor, out var color) ? color : app.Id switch
    {
        "antigravity" => Color.FromArgb(78, 119, 235),
        "codex" => Color.FromArgb(49, 64, 89),
        "muse" => Color.FromArgb(34, 123, 202),
        "claude" => Color.FromArgb(207, 114, 81),
        "deepseek" => Color.FromArgb(78, 100, 230),
        _ => Blue
    };

    public static bool TryColor(string? value, out Color color)
    {
        color = Color.Empty;
        if (value is not { Length: 7 } || value[0] != '#'
            || !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int rgb)) return false;
        color = Color.FromArgb(255, Color.FromArgb(rgb));
        return true;
    }

    public static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Rounded(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }
}
