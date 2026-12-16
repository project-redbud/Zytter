using Godot;

namespace Zytter.Client;

/// <summary>
/// 右上角齿轮设置按钮：程序绘制齿轮图标 + 白粉圆角底板，点击弹出设置窗（主界面/战斗界面共用）。
/// </summary>
public partial class SettingsButton : Button
{
    private const int GearSize = 64;
    private static Texture2D? _gearTexture;

    private int _contentPadding = 6;

    /// <summary>把齿轮按钮挂到宿主 Control 右上角（默认 46×46、距边 14px；战斗界面可传更小尺寸）。</summary>
    public static SettingsButton Attach(Control host, int size = 46, int marginRight = 14, int marginTop = 14)
    {
        var button = new SettingsButton
        {
            Name = "SettingsBtn",
            TooltipText = "设置",
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(size, size),
            _contentPadding = size >= 44 ? 6 : 4,
        };
        host.AddChild(button);
        button.SetAnchorsPreset(LayoutPreset.TopRight);
        button.OffsetLeft = -(marginRight + size);
        button.OffsetTop = marginTop;
        button.OffsetRight = -marginRight;
        button.OffsetBottom = marginTop + size;
        return button;
    }

    public override void _Ready()
    {
        Flat = false;
        Icon = GetGearTexture();
        ExpandIcon = true;
        IconAlignment = HorizontalAlignment.Center;

        AddThemeStyleboxOverride("normal", MakeStyle(
            new Color(1f, 0.975f, 0.985f, 0.92f), new Color(0.95f, 0.6f, 0.72f, 1f), _contentPadding));
        AddThemeStyleboxOverride("hover", MakeStyle(
            new Color(1f, 0.9f, 0.935f, 0.97f), new Color(0.93f, 0.45f, 0.62f, 1f), _contentPadding));
        AddThemeStyleboxOverride("pressed", MakeStyle(
            new Color(1f, 0.84f, 0.89f, 0.97f), new Color(0.93f, 0.45f, 0.62f, 1f), _contentPadding));
        AddThemeStyleboxOverride("focus", MakeStyle(
            new Color(1, 0.975f, 0.985f, 0.92f), new Color(0.95f, 0.6f, 0.72f, 1f), _contentPadding));

        Pressed += OnPressed;
    }

    private static StyleBoxFlat MakeStyle(Color bg, Color border, int padding)
    {
        var style = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomRight = 10,
            CornerRadiusBottomLeft = 10,
            ContentMarginLeft = padding,
            ContentMarginTop = padding,
            ContentMarginRight = padding,
            ContentMarginBottom = padding,
        };
        return style;
    }

    private void OnPressed()
    {
        if (!IsInsideTree())
            return;
        foreach (var node in GetTree().Root.FindChildren("SettingsWindow", "Window", true, false))
            return; // 设置窗已打开

        if (ResourceLoader.Load<PackedScene>("res://scenes/Settings.tscn") is not { } scene)
            return;
        var window = scene.Instantiate<Window>();
        window.Name = "SettingsWindow";
        window.Exclusive = true;
        Node host = GetTree().CurrentScene ?? (Node)GetTree().Root;
        host.AddChild(window);
        window.CloseRequested += window.QueueFree;
        window.PopupCentered();
    }

    /// <summary>程序生成透明底粉色齿轮贴图（8 齿、中孔，边缘抗锯齿）。</summary>
    private static Texture2D GetGearTexture()
    {
        if (_gearTexture is not null)
            return _gearTexture;

        var image = Image.CreateEmpty(GearSize, GearSize, false, Image.Format.Rgba8);
        image.Fill(new Color(0, 0, 0, 0));
        float center = (GearSize - 1) / 2f;
        var color = new Color(0.9f, 0.32f, 0.5f, 1f);
        for (int y = 0; y < GearSize; y++)
        {
            for (int x = 0; x < GearSize; x++)
            {
                float dx = x - center;
                float dy = y - center;
                float distance = Mathf.Sqrt(dx * dx + dy * dy);
                float angle = Mathf.Atan2(dy, dx);
                float tooth = Mathf.SmoothStep(-0.2f, 0.2f, Mathf.Cos(angle * 8f));
                float outer = Mathf.Lerp(19f, 27f, tooth);
                float alpha = Mathf.Clamp(outer - distance + 0.5f, 0, 1)
                              * Mathf.Clamp(distance - 6.5f + 0.5f, 0, 1);
                if (alpha > 0.001f)
                    image.SetPixel(x, y, new Color(color.R, color.G, color.B, alpha));
            }
        }
        _gearTexture = ImageTexture.CreateFromImage(image);
        return _gearTexture;
    }
}
