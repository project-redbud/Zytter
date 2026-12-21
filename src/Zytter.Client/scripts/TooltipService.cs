using Godot;

namespace Zytter.Client;

/// <summary>
/// 自定义浮动提示框：用于移动端点按技能图标、以及长按任意带 TooltipText 的控件时显示
/// （Godot 默认 tooltip 只响应桌面悬停，触摸屏长按不会弹出）。
/// </summary>
public static class TooltipPopup
{
    private const float MaxWidth = 420f;
    private static Node? _current;

    public static void Hide()
    {
        if (_current is not null && GodotObject.IsInstanceValid(_current))
            _current.QueueFree();
        _current = null;
    }

    /// <summary>在锚定控件下方（放不下则上方）显示提示；atPoint 用于长按场景，显示在触点附近。</summary>
    public static void Show(Node context, string text, Rect2? anchorRect = null, Vector2? atPoint = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        Hide();
        if (!GodotObject.IsInstanceValid(context) || !context.IsInsideTree()) return;
        var viewport = context.GetViewport();
        if (viewport is not Node vpNode) return;

        var layer = new CanvasLayer { Layer = 120, Name = "TooltipPopupLayer" };
        vpNode.AddChild(layer);
        _current = layer;

        var style = new StyleBoxFlat
        {
            BgColor = new Color(1f, 0.985f, 0.99f, 0.98f),
            BorderColor = new Color(0.93f, 0.45f, 0.62f, 1f),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomRight = 10,
            CornerRadiusBottomLeft = 10,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10,
            ShadowColor = new Color(0.2f, 0.1f, 0.15f, 0.22f),
            ShadowSize = 6,
            ShadowOffset = new Vector2(0, 3),
        };
        var panel = new PanelContainer { Name = "TooltipPanel", MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", style);

        // 估算文本宽度：短提示收紧，长提示限制在 MaxWidth 内自动换行（含左右 12px 内边距）
        float widest = 0;
        foreach (string line in text.Split('\n'))
        {
            float w = 0;
            foreach (char ch in line)
                w += ch > 127 ? 16.5f : 8.8f;
            if (w > widest) widest = w;
        }
        float width = Mathf.Clamp(widest + 34f, 96f, MaxWidth);

        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(width, 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", 15);
        label.AddThemeColorOverride("font_color", new Color(0.26f, 0.17f, 0.25f, 1f));
        panel.AddChild(label);
        layer.AddChild(panel);

        Vector2 minSize = panel.GetCombinedMinimumSize();
        Rect2 visible = viewport.GetVisibleRect();
        float maxX = Mathf.Max(8f, visible.Size.X - minSize.X - 8f);
        float maxY = Mathf.Max(8f, visible.Size.Y - minSize.Y - 8f);
        Vector2 pos;
        if (anchorRect is { } r)
        {
            pos = new Vector2(r.Position.X + r.Size.X * 0.5f - minSize.X * 0.5f, r.End.Y + 8f);
            if (pos.Y > maxY)
            {
                pos.Y = Mathf.Max(8f, r.Position.Y - minSize.Y - 8f);
                if (pos.Y <= 8f && r.End.Y + 8f <= maxY) pos.Y = r.End.Y + 8f;
            }
            pos.X = Mathf.Clamp(pos.X, 8f, maxX);
        }
        else
        {
            Vector2 p = atPoint ?? new Vector2(visible.Size.X * 0.5f, visible.Size.Y * 0.5f);
            pos = new Vector2(Mathf.Clamp(p.X + 10f, 8f, maxX), p.Y - minSize.Y - 14f);
            if (pos.Y < 8f) pos.Y = Mathf.Clamp(p.Y + 24f, 8f, maxY);
        }
        panel.Position = pos;
        panel.Size = minSize;

        var tree = context.GetTree();
        if (tree is not null)
        {
            var timer = tree.CreateTimer(6.0);
            timer.Timeout += () =>
            {
                if (GodotObject.IsInstanceValid(layer))
                {
                    if (ReferenceEquals(_current, layer)) _current = null;
                    layer.QueueFree();
                }
            };
        }
    }
}

/// <summary>
/// 触摸长按显示 tooltip 的输入侦听节点：把自己挂到每个 Window（含根视口）上，
/// 长按（约 0.55 秒）命中带 TooltipText 的控件时弹出 <see cref="TooltipPopup"/>，并吞掉长按后的抬起事件避免误触按钮。
/// </summary>
public partial class LongPressCatcher : Node
{
    private const ulong LongPressMs = 550;
    private const float MoveTolerance = 20f;

    private bool _pressed;
    private bool _longPressTriggered;
    private bool _suppressEmulatedRelease;
    private Vector2 _pressPos;
    private ulong _pressStartMs;

    public override void _Ready()
    {
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (!_pressed || _longPressTriggered) return;
        if (Time.GetTicksMsec() - _pressStartMs < LongPressMs) return;

        var control = FindTooltipControl(_pressPos);
        _pressed = false;
        if (control is null) return;
        _longPressTriggered = true;
        _suppressEmulatedRelease = true;
        TooltipPopup.Show(this, control.TooltipText, atPoint: _pressPos);
    }

    public override void _Input(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventScreenTouch touch:
                if (touch.Pressed)
                {
                    TooltipPopup.Hide();
                    _pressed = true;
                    _longPressTriggered = false;
                    _suppressEmulatedRelease = false;
                    _pressPos = touch.Position;
                    _pressStartMs = Time.GetTicksMsec();
                }
                else
                {
                    if (_longPressTriggered)
                        GetViewport().SetInputAsHandled();
                    _pressed = false;
                }
                break;

            case InputEventScreenDrag drag when _pressed:
                if (drag.Position.DistanceTo(_pressPos) > MoveTolerance)
                {
                    _pressed = false;
                    _longPressTriggered = false;
                    _suppressEmulatedRelease = false;
                    TooltipPopup.Hide();
                }
                break;

            case InputEventMouseButton mb:
                bool emulated = mb.Device == -1; // DEVICE_ID_EMULATION：触摸模拟出的鼠标事件
                if (mb.ButtonIndex == MouseButton.Left)
                {
                    if (!mb.Pressed && emulated && _suppressEmulatedRelease)
                    {
                        // 触摸模拟的鼠标抬起：长按已弹过 tooltip，吞掉以阻止按钮触发
                        _suppressEmulatedRelease = false;
                        GetViewport().SetInputAsHandled();
                    }
                    else if (mb.Pressed && !emulated)
                    {
                        TooltipPopup.Hide(); // 桌面点击隐藏残留浮层
                    }
                }
                break;
        }
    }

    private Control? FindTooltipControl(Vector2 pos)
    {
        Control? found = FindControlAt(GetViewport(), pos);
        while (found is not null)
        {
            if (!string.IsNullOrEmpty(found.TooltipText)) return found;
            found = found.GetParent() as Control;
        }
        return null;
    }

    private static Control? FindControlAt(Node node, Vector2 pos)
    {
        for (int i = node.GetChildCount() - 1; i >= 0; i--)
        {
            Node child = node.GetChild(i);
            if (child is CanvasItem ci && !ci.IsVisibleInTree()) continue;
            if (child is Control c)
            {
                if (c.IsQueuedForDeletion()) continue;
                if (c.MouseFilter == Control.MouseFilterEnum.Ignore)
                {
                    Control? deeperIgnore = FindControlAt(c, pos);
                    if (deeperIgnore is not null) return deeperIgnore;
                    continue;
                }
                if (!c.GetGlobalRect().HasPoint(pos)) continue;
                Control? deeper = FindControlAt(c, pos);
                return deeper ?? c;
            }
            Control? sub = FindControlAt(child, pos);
            if (sub is not null) return sub;
        }
        return null;
    }
}

/// <summary>
/// 自动加载单例：管理触摸长按 tooltip。根视口由自身负责；额外的模态 Window（图鉴/结算/赛季等）
/// 在加入场景树时自动挂一个 <see cref="LongPressCatcher"/> 子节点，保证窗口内 tooltip 同样支持长按。
/// </summary>
public partial class TooltipService : LongPressCatcher
{
    public override void _Ready()
    {
        base._Ready();
        GetTree().NodeAdded += OnNodeAdded;
        // 根视口自身由本单例充当侦听器；若当前场景树在 ToSignal 前已存在子 Window，补挂
        AttachToExistingWindows(GetTree().Root);
    }

    private void OnNodeAdded(Node node)
    {
        if (node is Window w && node != GetTree().Root && node is not Popup)
            w.AddChild(new LongPressCatcher { Name = "LongPressCatcher" });
    }

    private void AttachToExistingWindows(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Window w && child != GetTree().Root && child is not Popup)
                w.AddChild(new LongPressCatcher { Name = "LongPressCatcher" });
            AttachToExistingWindows(child);
        }
    }
}
