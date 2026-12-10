using System.ComponentModel;

namespace AISwitcher;

internal sealed class DockSurface : Panel
{
    internal static readonly (DockAction Command, string Label)[] Tools =
    [
        (DockAction.Pending, "跳到待处理 AI"),
        (DockAction.Broadcast, "一键群问"),
        (DockAction.SplitTopBottom, "上下双 AI 分屏（切换条所在屏）"),
        (DockAction.SplitLeftRight, "左右双 AI 分屏（默认左横屏）"),
        (DockAction.Expand, "放大 / 还原"),
        (DockAction.Return, "返回工作"),
        (DockAction.ToggleAi, "藏起 / 恢复全部 AI"),
        (DockAction.Reset, "归位"),
        (DockAction.Settings, "设置")
    ];

    private const int ToolsWidth = 332;
    private const int CardMin = 114;
    private int _dividerX, _dividerTop, _dividerHeight;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public DockButton[] Cards { get; private set; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public IReadOnlyDictionary<DockAction, DockToolButton> ToolButtons { get; }

    public DockSurface()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = DockTheme.Fog;
        ToolButtons = Tools.ToDictionary(item => item.Command, item => new DockToolButton(item.Command)
            { AccessibleName = item.Label, AccessibleDescription = item.Label });
        Controls.AddRange(ToolButtons.Values.ToArray());
    }

    public void SetSlots(IReadOnlyList<AppProfile> apps, string directory)
    {
        SuspendLayout();
        foreach (var button in Cards) button.Dispose();
        Cards = apps.Select((app, index) => new DockButton
        {
            Text = app.Name, AccessibleName = app.Name, Hint = (index + 1).ToString(), Accent = DockTheme.Accent(app),
            ProductIcon = ProductIcons.Load(app, directory), AllowDrop = true
        }).ToArray();
        Controls.AddRange(Cards);
        ResumeLayout(true);
    }

    public void ApplyTheme()
    {
        BackColor = DockTheme.Fog;
        foreach (Control control in Controls) control.BackColor = BackColor;
        Invalidate(true);
    }

    private static bool Wrap(float width, int count) => width < count * CardMin + ToolsWidth + 20;
    public static int LogicalHeight(float width, int count) => Wrap(width, count) ? 89 : 54;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (ToolButtons == null || Cards.Length == 0 || Width <= 0) return;
        float scale = DeviceDpi / 96f;
        int Px(float value) => (int)Math.Round(value * scale);
        bool wrap = Wrap(Width / scale, Cards.Length);
        int inset = Px(10), gap = Px(6);
        int toolsWidth = Math.Min(Px(ToolsWidth), Width - 2 * inset);
        int toolStart = Width - inset - toolsWidth;
        int cardStart = inset, cardEnd = wrap ? Width - inset : toolStart - Px(11);
        int cardsWidth = Math.Max(0, cardEnd - cardStart - gap * (Cards.Length - 1));
        for (int i = 0; i < Cards.Length; i++)
        {
            int left = cardStart + i * gap + i * cardsWidth / Cards.Length;
            int right = cardStart + i * gap + (i + 1) * cardsWidth / Cards.Length;
            Cards[i].SetBounds(left, Px(2), right - left, Px(50));
        }

        int y = wrap ? Px(52) : Px(9);
        for (int i = 0; i < Tools.Length; i++)
        {
            int left = toolStart + i * toolsWidth / Tools.Length;
            int right = toolStart + (i + 1) * toolsWidth / Tools.Length;
            ToolButtons[Tools[i].Command].SetBounds(left, y, right - left - gap, Px(36));
        }
        _dividerX = toolStart - Px(5);
        _dividerTop = Px(12);
        _dividerHeight = wrap ? 0 : Px(30);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(DockTheme.Divider);
        using var highlight = new Pen(DockTheme.Highlight);
        e.Graphics.DrawLine(line, 0, 0, Width, 0);
        e.Graphics.DrawLine(highlight, 0, 1, Width, 1);
        if (_dividerHeight > 0) e.Graphics.DrawLine(line, _dividerX, _dividerTop, _dividerX, _dividerTop + _dividerHeight);
        else if (Cards.Length > 0) e.Graphics.DrawLine(line, ToolButtons[DockAction.Pending].Left, Cards[0].Bottom, Width - 8, Cards[0].Bottom);
    }
}
