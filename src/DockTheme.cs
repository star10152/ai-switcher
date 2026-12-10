using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace AISwitcher;

internal static class DockTheme
{
    public const string FontName = "Microsoft YaHei UI";
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static string NormalizeMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => "system"
    };

    public static bool ResolveDark(string? mode, bool systemDark) => NormalizeMode(mode) switch
    {
        "dark" => true,
        "light" => false,
        _ => systemDark
    };

    public static void Apply(string mode)
    {
        bool dark = ResolveDark(mode, NormalizeMode(mode) == "system" && ReadSystemDark());
        if (IsDark == dark) return;
        IsDark = dark;
        Changed?.Invoke();
    }

    internal static bool ReadSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    internal static Color Tone(int light, int dark) => Color.FromArgb(unchecked((int)0xff000000) | (IsDark ? dark : light));
    public static Color Fog => Tone(0xecf0f7, 0x181c24);
    public static Color Panel => Tone(0xfcfdff, 0x202633);
    public static Color Input => Tone(0xffffff, 0x252d3c);
    public static Color Ink => Tone(0x233143, 0xe7edf8);
    public static Color Muted => Tone(0x647387, 0xa9b6ca);
    public static Color Blue => Tone(0x356ccf, 0x9bbdff);
    public static Color PrimaryButton => Tone(0x356ccf, 0x315da6);
    public static Color Green => Tone(0x0d8e63, 0x7ae4b8);
    public static Color Amber => Tone(0xaa6a10, 0xffcd7d);
    public static Color Border => Tone(0xd4ddeb, 0x3b465d);
    public static Color Divider => Tone(0xe1e7f0, 0x2b3344);
    public static Color Highlight => Tone(0xfcfdff, 0x222938);
    public static Color Selection => Tone(0xe3efff, 0x2d405c);
    public static Color Hover => Tone(0xe9eef7, 0x2a3346);
    public static Color IconTile => Tone(0xeaf0fa, 0x313b50);

    public static void Track(Form form, Action apply)
    {
        Changed += apply;
        form.Disposed += (_, _) => Changed -= apply;
        form.HandleCreated += (_, _) => ApplyNative(form);
        apply();
    }

    public static void ApplyNative(Form form)
    {
        if (form.IsHandleCreated) Native.ApplyImmersiveTheme(form.Handle, IsDark);
    }

    public static void StyleDialog(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            child.ForeColor = Ink;
            if (child is TextBoxBase or ListBox or ListView) child.BackColor = Input;
            if (child is ButtonBase button && button.FlatStyle == FlatStyle.Flat)
            {
                button.BackColor = Panel;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = Hover;
                button.FlatAppearance.MouseDownBackColor = Selection;
                button.FlatAppearance.CheckedBackColor = Selection;
            }
            StyleDialog(child);
        }
    }

    internal sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Panel;
        public override Color ImageMarginGradientBegin => Panel;
        public override Color ImageMarginGradientMiddle => Panel;
        public override Color ImageMarginGradientEnd => Panel;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color MenuItemSelected => Selection;
        public override Color MenuItemSelectedGradientBegin => Selection;
        public override Color MenuItemSelectedGradientEnd => Selection;
        public override Color CheckBackground => Hover;
        public override Color CheckSelectedBackground => Selection;
        public override Color SeparatorDark => Divider;
        public override Color SeparatorLight => Panel;
    }

    internal sealed class MenuRenderer() : ToolStripProfessionalRenderer(new MenuColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ink : Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Muted;
            base.OnRenderArrow(e);
        }
    }

    public static (Color Glow, Color Ink, Color Tint) ActivityColors(ActivityState state) => state switch
    {
        ActivityState.Working => (Tone(0x3d90ed, 0x73b1ff), Blue, Tone(0xf4f9ff, 0x242f44)),
        ActivityState.Waiting => (Tone(0xd58d17, 0xf3b951), Amber, Tone(0xfff9ee, 0x322d2b)),
        ActivityState.Failed => (Tone(0xdc4148, 0xfb797f), Tone(0xbe3337, 0xffa1a5), Tone(0xfff6f7, 0x352831)),
        ActivityState.CompletedUnread => (Tone(0x16a66f, 0x56d8ac), Green, Tone(0xf2fcf7, 0x223331)),
        _ => default
    };

    public static void DrawGlow(Graphics graphics, RectangleF card, float radius, Color color, float pulse)
    {
        float reach = 4.1f + pulse * 0.4f;
        float strength = (IsDark ? 0.66f : 0.83f) + pulse * 0.47f;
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

    public static Color VisibleAccent(Color color) => IsDark
        ? Color.FromArgb((color.R * 3 + 255) / 4, (color.G * 3 + 255) / 4, (color.B * 3 + 255) / 4) : color;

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
