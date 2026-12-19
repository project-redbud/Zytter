using Godot;
using System.Collections.Generic;
using Zytter.Core.Buffs;

namespace Zytter.Client;

/// <summary>
/// 战斗视觉反馈层（纯代码绘制，不拦截鼠标）：
/// - 浮动伤害数字：红色=物理伤害、蓝色=魔法伤害、白色=真实伤害（带深色描边与类型小字，任何底色都清晰）；
/// - 受击反应：目标头像缩放回弹/抖动/染色闪光、整体镜头缩放冲击与倾斜微震、全屏类型色闪光；
/// - 属性化命中特效：物理=交叉斩击+火花、魔法=法阵符文环+星屑、真实=白金光爆+冲击波十字闪光；
/// - 附加：治疗绿色回升数字与光环、闪避文字、阵亡爆散。
/// </summary>
public partial class BattleFx : Control
{
    private enum FxKind
    {
        PhysicalSlash,
        MagicalBurst,
        TrueShockwave,
        HealGlow,
        DeathBurst,
        DodgeFlash,
    }

    private sealed class BurstFx
    {
        public FxKind Kind;
        public Vector2 Origin;
        public Color Color;
        public float Age;
        public float Delay;
        public float Duration;
        public float Size;
        public float Seed;
    }

    private sealed class FloatFx
    {
        public Control Node = null!;
        public Vector2 Origin;
        public Vector2 Drift;
        public float Age;
        public float Delay;
        public float Duration;
        public float Tilt;
    }

    private sealed class PortraitHit
    {
        public TextureRect? Portrait;
        public Color FlashColor = Colors.White;
        public float Age;
        public float Duration;
        public float Power;
        public float Sign;
        public bool Active;
    }

    // 颜色规范：红=物理、蓝=魔法、白=真实
    private static readonly Color PhysicalColor = new(1.0f, 0.24f, 0.32f, 1f);
    private static readonly Color MagicalColor = new(0.28f, 0.68f, 1.0f, 1f);
    private static readonly Color TrueColor = new(1.0f, 0.99f, 0.94f, 1f);
    private static readonly Color HealColor = new(0.22f, 0.86f, 0.5f, 1f);
    private static readonly Color OutlineColor = new(0.11f, 0.055f, 0.14f, 0.96f);

    private Control? _root;
    private TextureRect? _selfPortrait;
    private TextureRect? _enemyPortrait;

    private readonly List<BurstFx> _bursts = new();
    private readonly List<FloatFx> _floats = new();
    private readonly PortraitHit _selfHit = new();
    private readonly PortraitHit _enemyHit = new();

    // 镜头冲击
    private bool _shakeActive;
    private float _shakeAge;
    private float _shakeDuration;
    private float _shakeStrength;

    // 全屏闪光
    private Color _flashColor = Colors.White;
    private float _flashAge;
    private float _flashDuration;
    private float _flashAlpha;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(true);
    }

    /// <summary>绑定战斗主布局与双方英雄头像（由 Battle._Ready 调用）。</summary>
    public void Bind(Control root, TextureRect selfPortrait, TextureRect enemyPortrait)
    {
        _root = root;
        _selfPortrait = selfPortrait;
        _enemyPortrait = enemyPortrait;
    }

    // ==================== 对外入口 ====================

    /// <summary>造成伤害：按类型生成对应颜色的浮动数字 + 命中特效 + 受击反馈。</summary>
    public void PlayDamage(bool onSelf, int amount, DamageType type)
    {
        if (amount <= 0) return;

        Color color = type switch
        {
            DamageType.Physical => PhysicalColor,
            DamageType.Magical => MagicalColor,
            DamageType.True => TrueColor,
            _ => PhysicalColor,
        };
        string tag = type switch
        {
            DamageType.Physical => "物理",
            DamageType.Magical => "魔法",
            DamageType.True => "真实",
            _ => "",
        };
        int fontSize = amount >= 30 ? 62 : amount >= 20 ? 56 : amount >= 12 ? 50 : 44;
        if (type == DamageType.True) fontSize += 4;
        float size = Mathf.Clamp(58f + amount * 2.4f, 66f, 138f);
        if (type == DamageType.True) size += 14f;

        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center, $"-{amount}", tag, color, fontSize, 0f);

        switch (type)
        {
            case DamageType.Physical:
                AddBurst(FxKind.PhysicalSlash, center, color, size, 0.42f);
                TriggerPortraitHit(onSelf, new Color(1.0f, 0.42f, 0.42f), 1.0f, 0.34f);
                StartShake(Mathf.Clamp(0.62f + amount / 34f, 0.65f, 1.45f));
                StartFlash(new Color(color.R, color.G, color.B, 1f), 0.10f, 0.16f);
                break;

            case DamageType.Magical:
                AddBurst(FxKind.MagicalBurst, center, color, size, 0.55f);
                TriggerPortraitHit(onSelf, new Color(0.52f, 0.78f, 1.0f), 1.0f, 0.34f);
                StartShake(Mathf.Clamp(0.58f + amount / 38f, 0.6f, 1.3f));
                StartFlash(new Color(color.R, color.G, color.B, 1f), 0.10f, 0.18f);
                break;

            default:
                AddBurst(FxKind.TrueShockwave, center, color, size, 0.58f);
                TriggerPortraitHit(onSelf, new Color(1.0f, 0.98f, 0.9f), 1.25f, 0.4f);
                StartShake(Mathf.Clamp(0.9f + amount / 28f, 0.95f, 1.65f));
                StartFlash(new Color(1.0f, 0.94f, 0.74f, 1f), 0.18f, 0.22f);
                break;
        }
    }

    /// <summary>治疗回复：绿色 +N 浮动数字与柔光。</summary>
    public void PlayHeal(bool onSelf, int amount)
    {
        if (amount <= 0) return;
        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center, $"+{amount}", "回复", HealColor, 44, 0f);
        AddBurst(FxKind.HealGlow, center, HealColor, 78f, 0.62f);
        TriggerPortraitHit(onSelf, new Color(0.55f, 1.0f, 0.68f), 0.55f, 0.3f);
    }

    /// <summary>闪避：浅青色「闪避」文字与风痕。</summary>
    public void PlayDodge(bool onSelf)
    {
        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center, "闪避", "", new Color(0.72f, 0.94f, 1.0f, 1f), 38, 0f);
        AddBurst(FxKind.DodgeFlash, center, new Color(0.72f, 0.94f, 1.0f, 1f), 74f, 0.38f);
    }

    /// <summary>英雄阵亡：暗红爆散与「阵亡」文字。</summary>
    public void PlayDeath(bool onSelf)
    {
        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center + new Vector2(0, -26), "阵亡", "", new Color(0.95f, 0.25f, 0.36f, 1f), 40, 0.12f);
        AddBurst(FxKind.DeathBurst, center, new Color(0.9f, 0.22f, 0.32f, 1f), 112f, 0.75f);
        StartShake(1.15f);
        StartFlash(new Color(0.55f, 0.12f, 0.2f, 1f), 0.14f, 0.28f);
    }

    // ==================== 生成与控制 ====================

    private Vector2 PortraitCenter(bool onSelf)
    {
        var portrait = onSelf ? _selfPortrait : _enemyPortrait;
        if (portrait is null || !IsInstanceValid(portrait))
            return Size * 0.5f;
        Vector2 globalCenter = portrait.GetGlobalRect().GetCenter();
        return globalCenter - GetGlobalRect().Position;
    }

    private void AddBurst(FxKind kind, Vector2 origin, Color color, float size, float duration, float delay = 0f)
    {
        if (_bursts.Count >= 48) _bursts.RemoveAt(0);
        _bursts.Add(new BurstFx
        {
            Kind = kind,
            Origin = origin,
            Color = color,
            Size = size,
            Duration = duration,
            Delay = delay,
            Age = 0f,
            Seed = GD.Randf() * Mathf.Tau,
        });
        QueueRedraw();
    }

    private void TriggerPortraitHit(bool onSelf, Color flashColor, float power, float duration)
    {
        var h = onSelf ? _selfHit : _enemyHit;
        h.Portrait = onSelf ? _selfPortrait : _enemyPortrait;
        h.FlashColor = flashColor;
        h.Power = power;
        h.Duration = duration;
        h.Age = 0f;
        h.Sign = GD.Randf() < 0.5f ? -1f : 1f;
        h.Active = h.Portrait is not null;
    }

    private void StartShake(float strength)
    {
        float remain = 1f;
        if (_shakeActive && _shakeDuration > 0f)
            remain = Mathf.Clamp(1f - _shakeAge / _shakeDuration, 0f, 1f);
        _shakeAge = 0f;
        _shakeDuration = 0.3f;
        _shakeStrength = Mathf.Max(strength * remain, strength);
        _shakeActive = true;
    }

    private void StartFlash(Color rgb, float alpha, float duration)
    {
        _flashColor = rgb;
        _flashAlpha = alpha;
        _flashAge = 0f;
        _flashDuration = duration;
    }

    private void SpawnFloatText(Vector2 center, string text, string sub, Color color, int fontSize, float extraDelay)
    {
        if (_floats.Count >= 36)
        {
            var old = _floats[0];
            _floats.RemoveAt(0);
            if (IsInstanceValid(old.Node)) old.Node.QueueFree();
        }

        var box = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        box.AddThemeConstantOverride("separation", -8);

        var main = new Label
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        main.AddThemeFontSizeOverride("font_size", fontSize);
        main.AddThemeColorOverride("font_color", color);
        main.AddThemeColorOverride("font_outline_color", OutlineColor);
        main.AddThemeConstantOverride("outline_size", fontSize >= 54 ? 12 : 10);
        main.AddThemeColorOverride("font_shadow_color", new Color(0.04f, 0.02f, 0.07f, 0.35f));
        main.AddThemeConstantOverride("shadow_offset_x", 0);
        main.AddThemeConstantOverride("shadow_offset_y", 4);
        box.AddChild(main);

        if (!string.IsNullOrEmpty(sub))
        {
            var tag = new Label
            {
                Text = sub,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            tag.AddThemeFontSizeOverride("font_size", 15);
            tag.AddThemeColorOverride("font_color", new Color(color.R, color.G, color.B, 0.96f));
            tag.AddThemeColorOverride("font_outline_color", OutlineColor);
            tag.AddThemeConstantOverride("outline_size", 6);
            box.AddChild(tag);
        }

        AddChild(box);
        box.Size = box.GetCombinedMinimumSize();
        box.PivotOffset = box.Size * 0.5f;

        // 多段伤害同帧触发时做横向散开与轻微延迟，避免数字完全重叠；
        // 起始位置略低于头像中心，防止向上飘出屏幕顶部被裁切
        float scatterX = (float)GD.RandRange(-34.0, 34.0) * (extraDelay > 0f ? 1f : 0.55f);
        float scatterY = (float)GD.RandRange(-6.0, 8.0);
        Vector2 origin = center + new Vector2(scatterX, scatterY + 26f);

        box.Position = origin - box.Size * 0.5f;
        box.Modulate = new Color(1f, 1f, 1f, 0f);

        _floats.Add(new FloatFx
        {
            Node = box,
            Origin = origin,
            Drift = new Vector2((float)GD.RandRange(-18.0, 18.0), 0f),
            Age = 0f,
            Delay = extraDelay + (float)GD.RandRange(0.0, 0.05),
            Duration = 0.95f + (float)GD.RandRange(0.0, 0.15),
            Tilt = (float)GD.RandRange(-1.0, 1.0),
        });
    }

    // ==================== 每帧推进 ====================

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        bool redraw = false;

        // 命中特效
        if (_bursts.Count > 0)
        {
            for (int i = _bursts.Count - 1; i >= 0; i--)
            {
                var b = _bursts[i];
                b.Age += dt;
                if (b.Age >= b.Delay + b.Duration)
                    _bursts.RemoveAt(i);
            }
            redraw = true;
        }

        // 全屏闪光
        if (_flashAge < _flashDuration)
        {
            _flashAge += dt;
            redraw = true;
        }

        // 浮动数字
        if (_floats.Count > 0)
        {
            for (int i = _floats.Count - 1; i >= 0; i--)
            {
                var f = _floats[i];
                if (!IsInstanceValid(f.Node))
                {
                    _floats.RemoveAt(i);
                    continue;
                }
                f.Age += dt;
                float t = f.Age - f.Delay;
                if (t < 0f)
                {
                    f.Node.Modulate = new Color(1f, 1f, 1f, 0f);
                    continue;
                }

                float u = Mathf.Clamp(t / f.Duration, 0f, 1f);
                float easeOut = 1f - Mathf.Pow(1f - u, 3f);
                float x = f.Origin.X + f.Drift.X * easeOut;
                float y = f.Origin.Y - 72f * easeOut;

                float pop;
                if (u < 0.14f)
                {
                    float k = u / 0.14f;
                    float ek = 1f - Mathf.Pow(1f - k, 3f);
                    pop = Mathf.Lerp(0.35f, 1.34f, ek);
                }
                else
                {
                    float k = Mathf.Clamp((u - 0.14f) / 0.22f, 0f, 1f);
                    float ek = 1f - Mathf.Pow(1f - k, 3f);
                    pop = Mathf.Lerp(1.34f, 1.0f, ek);
                }

                float alpha = u < 0.62f ? 1f : 1f - (u - 0.62f) / 0.38f;
                Vector2 size = f.Node.Size;
                f.Node.PivotOffset = size * 0.5f;
                f.Node.Scale = new Vector2(pop, pop);
                f.Node.Position = new Vector2(x, y) - size * 0.5f;
                f.Node.Rotation = Mathf.DegToRad(5f) * f.Tilt * (1f - easeOut);
                f.Node.Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(alpha, 0f, 1f));

                if (u >= 1f)
                {
                    f.Node.QueueFree();
                    _floats.RemoveAt(i);
                }
            }
        }

        UpdatePortraitHit(_selfHit, dt);
        UpdatePortraitHit(_enemyHit, dt);
        UpdateShake(dt);

        if (redraw) QueueRedraw();
    }

    private void UpdateShake(float dt)
    {
        if (_root is null || !IsInstanceValid(_root)) return;
        if (!_shakeActive)
            return;

        _shakeAge += dt;
        float k = Mathf.Clamp(1f - _shakeAge / _shakeDuration, 0f, 1f);
        if (k <= 0f)
        {
            _root.Scale = Vector2.One;
            _root.Rotation = 0f;
            _shakeActive = false;
            return;
        }

        float damp = k * k;
        _root.PivotOffset = _root.Size * 0.5f;
        float zoom = 1f + 0.02f * damp * _shakeStrength;
        _root.Scale = new Vector2(zoom, zoom);
        _root.Rotation = Mathf.Sin(_shakeAge * 118f) * 0.008f * damp * _shakeStrength;
    }

    private static void UpdatePortraitHit(PortraitHit h, float dt)
    {
        if (!h.Active) return;
        var portrait = h.Portrait;
        if (portrait is null || !IsInstanceValid(portrait))
        {
            h.Active = false;
            return;
        }

        h.Age += dt;
        float u = h.Age / h.Duration;
        if (u >= 1f)
        {
            h.Active = false;
            portrait.Scale = Vector2.One;
            portrait.Rotation = 0f;
            portrait.Modulate = Colors.White;
            return;
        }

        // 快速被打出去，再带回弹余韵
        float bump = Mathf.Sin(Mathf.Min(u / 0.58f, 1f) * Mathf.Pi);
        float scale = 1f + 0.15f * bump * h.Power;
        float rot = h.Sign * 0.06f * bump * h.Power;

        float flash;
        if (u < 0.16f) flash = u / 0.16f;
        else flash = 1f - (u - 0.16f) / 0.84f;
        flash = Mathf.Clamp(flash, 0f, 1f) * 0.9f;

        portrait.PivotOffset = portrait.Size * 0.5f;
        portrait.Scale = new Vector2(scale, scale);
        portrait.Rotation = rot;
        portrait.Modulate = new Color(
            Mathf.Lerp(1f, h.FlashColor.R, flash),
            Mathf.Lerp(1f, h.FlashColor.G, flash),
            Mathf.Lerp(1f, h.FlashColor.B, flash),
            1f);
    }

    // ==================== 绘制 ====================

    public override void _Draw()
    {
        if (_flashAge < _flashDuration && _flashAlpha > 0f)
        {
            float k = 1f - _flashAge / _flashDuration;
            Vector2 area = Size.X > 1f ? Size : GetViewportRect().Size;
            DrawRect(new Rect2(Vector2.Zero, area),
                new Color(_flashColor.R, _flashColor.G, _flashColor.B, _flashAlpha * k * k), true);
        }

        foreach (var b in _bursts)
        {
            if (b.Age < b.Delay) continue;
            float u = Mathf.Clamp((b.Age - b.Delay) / b.Duration, 0f, 1f);
            switch (b.Kind)
            {
                case FxKind.PhysicalSlash:
                    DrawPhysicalSlash(b, u);
                    break;
                case FxKind.MagicalBurst:
                    DrawMagicalBurst(b, u);
                    break;
                case FxKind.TrueShockwave:
                    DrawTrueShockwave(b, u);
                    break;
                case FxKind.HealGlow:
                    DrawHealGlow(b, u);
                    break;
                case FxKind.DeathBurst:
                    DrawDeathBurst(b, u);
                    break;
                case FxKind.DodgeFlash:
                    DrawDodgeFlash(b, u);
                    break;
            }
        }
    }

    private void DrawPhysicalSlash(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.4f);
        float alpha = Mathf.Pow(fade, 1.35f);
        Color c = b.Color;

        // 两道交叉斩击：先深色垫底保证浅色背景可见，再叠红色刀光与白热核心
        for (int i = 0; i < 2; i++)
        {
            float ang = b.Seed * 0.35f + (i == 0 ? -0.7f : 0.78f);
            var dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            var normal = new Vector2(-dir.Y, dir.X) * (i == 0 ? -6f : 6f);
            float half = b.Size * (0.78f + 0.34f * e);
            float sweep = Mathf.Lerp(-0.5f, 0.5f, e);
            Vector2 from = b.Origin + dir * half * (sweep - 0.55f) + normal;
            Vector2 to = b.Origin + dir * half * (sweep + 0.55f) + normal;

            DrawLine(from, to, new Color(0.16f, 0.05f, 0.1f, alpha * 0.32f), 15f * fade + 3f, true);
            DrawLine(from, to, new Color(c.R, c.G, c.B, alpha * 0.92f), 9f * fade + 2f, true);
            DrawLine(from, to, new Color(1f, 0.93f, 0.93f, alpha), 3.5f * fade + 1f, true);
        }

        // 冲击环与中心闪光
        DrawArc(b.Origin, b.Size * (0.22f + 0.88f * e), 0f, Mathf.Tau, 40,
            new Color(c.R, c.G, c.B, alpha * 0.85f), 5f * fade + 1.5f, true);
        DrawCircle(b.Origin, b.Size * 0.2f * fade, new Color(1f, 0.94f, 0.9f, alpha * 0.55f));

        // 放射状火花
        int sparks = 10;
        for (int i = 0; i < sparks; i++)
        {
            float a = b.Seed + i * Mathf.Tau / sparks;
            var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            float r0 = b.Size * (0.22f + 0.6f * e);
            float r1 = r0 + b.Size * 0.3f * fade;
            DrawLine(b.Origin + d * r0, b.Origin + d * r1, new Color(c.R, c.G, c.B, alpha * 0.9f), 3f * fade + 1f, true);
        }
    }

    private void DrawMagicalBurst(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.25f);
        Color c = b.Color;

        // 外层深蓝垫底 + 蓝色法环 + 内层亮环
        float outerR = b.Size * (0.22f + 0.95f * e);
        DrawArc(b.Origin, outerR, 0f, Mathf.Tau, 48, new Color(0.03f, 0.1f, 0.24f, alpha * 0.3f), 11f * fade + 3f, true);
        DrawArc(b.Origin, outerR, 0f, Mathf.Tau, 48, new Color(c.R, c.G, c.B, alpha), 5.5f * fade + 1.5f, true);
        DrawArc(b.Origin, b.Size * (0.1f + 0.55f * e), 0f, Mathf.Tau, 36,
            new Color(0.74f, 0.93f, 1f, alpha * 0.9f), 3f * fade + 1f, true);

        // 魔法光晕核
        float glowK = Mathf.Sin(Mathf.Min(u / 0.62f, 1f) * Mathf.Pi);
        DrawCircle(b.Origin, b.Size * 0.34f * glowK, new Color(0.4f, 0.76f, 1f, alpha * 0.3f));

        // 环绕旋转的菱形星屑
        int diamonds = 9;
        for (int i = 0; i < diamonds; i++)
        {
            float ang = b.Seed + i * Mathf.Tau / diamonds + u * 1.3f;
            var d = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            float r = b.Size * (0.3f + 0.82f * e);
            Vector2 p = b.Origin + d * r;
            float s = 7.5f * fade + 1.8f;
            var pts = new[]
            {
                p + new Vector2(0f, -s),
                p + new Vector2(s, 0f),
                p + new Vector2(0f, s),
                p + new Vector2(-s, 0f),
            };
            DrawColoredPolygon(pts, new Color(0.74f, 0.93f, 1f, alpha));
        }

        // 四向星芒
        for (int i = 0; i < 4; i++)
        {
            float a = b.Seed * 0.5f + i * Mathf.Tau / 4f + u * 0.4f;
            var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            Vector2 p0 = b.Origin + d * b.Size * 0.12f;
            Vector2 p1 = b.Origin + d * b.Size * (0.45f + 0.55f * e);
            DrawLine(p0, p1, new Color(c.R, c.G, c.B, alpha * 0.85f), 4f * fade + 1f, true);
        }
    }

    private void DrawTrueShockwave(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.6f);
        float alpha = Mathf.Pow(fade, 1.1f);
        Color c = b.Color;

        float ringR = b.Size * (0.2f + 1.02f * e);
        // 深色外描边 + 纯白冲击环 + 金辉内环，浅色底上依然醒目
        DrawArc(b.Origin, ringR, 0f, Mathf.Tau, 56, new Color(0.14f, 0.07f, 0.16f, alpha * 0.42f), 15f * fade + 3f, true);
        DrawArc(b.Origin, ringR, 0f, Mathf.Tau, 56, new Color(c.R, c.G, c.B, alpha), 7f * fade + 2f, true);
        DrawArc(b.Origin, ringR * 0.72f, 0f, Mathf.Tau, 44, new Color(1f, 0.86f, 0.55f, alpha * 0.9f), 4f * fade + 1f, true);

        // 八向十字闪光（长短交错）
        for (int i = 0; i < 8; i++)
        {
            float a = b.Seed * 0.35f + i * Mathf.Tau / 8f;
            var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            float len = b.Size * (i % 2 == 0 ? 1.08f : 0.68f) * (0.32f + 0.8f * e);
            Vector2 p0 = b.Origin + d * b.Size * 0.1f;
            Vector2 p1 = b.Origin + d * len;
            DrawLine(p0, p1, new Color(0.14f, 0.07f, 0.16f, alpha * 0.38f), 10f * fade + 2f, true);
            DrawLine(p0, p1, new Color(1f, 0.99f, 0.94f, alpha), 4.5f * fade + 1.5f, true);
        }

        // 白热核心
        DrawCircle(b.Origin, b.Size * 0.28f * fade, new Color(1f, 0.99f, 0.95f, alpha * 0.85f));
        DrawCircle(b.Origin, b.Size * 0.14f * fade, new Color(1f, 0.88f, 0.6f, alpha * 0.7f));
    }

    private void DrawHealGlow(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.2f);
        Color c = b.Color;

        DrawArc(b.Origin, b.Size * (0.2f + 0.68f * e), 0f, Mathf.Tau, 36,
            new Color(c.R, c.G, c.B, alpha * 0.85f), 4f * fade + 1f, true);

        // 上升的十字光点
        for (int i = 0; i < 8; i++)
        {
            float fx = (i - 3.5f) * b.Size * 0.14f;
            float phase = (u * 1.2f + i * 0.13f) % 1f;
            float px = b.Origin.X + fx + Mathf.Sin(phase * 6f + i) * 5f;
            float py = b.Origin.Y + 26f - (b.Size * 0.95f) * phase;
            float pa = alpha * (1f - phase * 0.7f);
            float s = 4.2f * (0.7f + 0.3f * (1f - phase));
            DrawLine(new Vector2(px - s, py), new Vector2(px + s, py), new Color(0.8f, 1f, 0.88f, pa), 2.2f, true);
            DrawLine(new Vector2(px, py - s), new Vector2(px, py + s), new Color(0.8f, 1f, 0.88f, pa), 2.2f, true);
        }
    }

    private void DrawDeathBurst(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.2f);
        float alpha = Mathf.Pow(fade, 1.15f);
        Color c = b.Color;

        DrawArc(b.Origin, b.Size * (0.18f + 0.95f * e), 0f, Mathf.Tau, 48,
            new Color(0.12f, 0.04f, 0.1f, alpha * 0.4f), 12f * fade + 3f, true);
        DrawArc(b.Origin, b.Size * (0.18f + 0.9f * e), 0f, Mathf.Tau, 48,
            new Color(c.R, c.G, c.B, alpha), 6f * fade + 1.5f, true);
        DrawCircle(b.Origin, b.Size * 0.3f * fade, new Color(0.25f, 0.06f, 0.14f, alpha * 0.45f));

        for (int i = 0; i < 12; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 12f;
            var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            float r0 = b.Size * (0.22f + 0.5f * e);
            float r1 = r0 + b.Size * (0.22f + 0.25f * (i % 2)) * fade;
            DrawLine(b.Origin + d * r0, b.Origin + d * r1, new Color(c.R, c.G, c.B, alpha * 0.9f), 4f * fade + 1.2f, true);
            DrawCircle(b.Origin + d * r1, 3.4f * fade + 1f, new Color(1f, 0.55f, 0.45f, alpha));
        }
    }

    private void DrawDodgeFlash(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.3f);
        Color c = b.Color;

        // 两条掠过的风痕弧线
        for (int i = 0; i < 2; i++)
        {
            float radius = b.Size * (0.55f + 0.25f * i + 0.32f * e);
            float start = b.Seed + (i == 0 ? -0.9f : 0.4f) + u * 1.8f;
            DrawArc(b.Origin, radius, start, start + 1.15f, 18,
                new Color(c.R, c.G, c.B, alpha * (0.9f - i * 0.25f)), 4.5f * fade + 1.2f, true);
        }
        for (int i = 0; i < 5; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 5f;
            var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            Vector2 p0 = b.Origin + d * b.Size * (0.3f + 0.35f * e);
            Vector2 p1 = b.Origin + d * b.Size * (0.55f + 0.45f * e);
            DrawLine(p0, p1, new Color(c.R, c.G, c.B, alpha * 0.85f), 3f * fade + 1f, true);
        }
    }
}
