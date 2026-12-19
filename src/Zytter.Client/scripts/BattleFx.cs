using Godot;
using System.Collections.Generic;
using Zytter.Core.Buffs;
using Zytter.Core.Data;

namespace Zytter.Client;

/// <summary>
/// 战斗视觉反馈层（纯代码绘制 + 轻量贴图节点，不拦截大部分鼠标）：
/// - 浮动伤害数字：红=物理 / 蓝=魔法 / 白=真实；治疗绿色 +N；魔力恢复蓝色浮字；
/// - 受击反应：目标头像缩放/抖动/染色闪光、整体镜头缩放冲击与微震、全屏类型色闪光；
/// - 普攻：短突进残影 + 挥击弧光 + 命中闪白 + 受击抖动；
/// - 对敌技能（贴近）：贴近轻推残影 + 目标红圈高亮 + 命中压暗背景 10% + 短震；
/// - 对敌技能（原地）：目标锁定/落点预警 + 技能图标弹道 + 延迟爆发命中；
/// - 自身技能：脚下光环/上升粒子 + 身体高亮；状态图标弹出（带 tooltip）；
/// - 道具：道具图标飞向目标 + 目标包裹光效（数值由治疗/魔力浮字呈现）；
/// - 穿戴装备：装备图标飞入角色 + 角色轮廓闪光 + 属性浮字；
/// - 阵亡：残影淡出；我方灰化；敌方碎裂 + 黑烟；换人：旧角色淡出 + 光柱 + 新角色落位亮相；
/// - 低血量：角色图标外圈红色呼吸脉动光环（阈值 30%，低频呼吸）。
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
        BasicSlash,
        TargetRedRing,
        MeleeImpact,
        TargetLockReticle,
        RangedImpact,
        SelfSkillRing,
        BodyHighlight,
        ItemWrapGlow,
        EquipFlash,
        SwitchPillar,
        DeathShatter,
        BlackSmoke,
        DimFlash,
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
        public float Delay;
        public float Duration;
        public float Power;
        public float Jitter;
        public float Sign;
        public bool Active;
    }

    private sealed class GhostFx
    {
        public TextureRect Node = null!;
        public Vector2 From;
        public Vector2 To;
        public Vector2 Size;
        public float StartScale = 1f;
        public float EndScale = 1f;
        public float StartRot;
        public float EndRot;
        public float Spin;
        public float ArcHeight;
        public float Delay;
        public float Age;
        public float Duration = 0.4f;
        public float AlphaFrom = 1f;
        public float AlphaTo = 1f;
        public Color Tint = Colors.White;
        public bool PingPong;
        public bool TailFade;
    }

    private sealed class PopupFx
    {
        public TextureRect Node = null!;
        public Vector2 Center;
        public float Age;
        public float Delay;
        public float Duration;
    }

    private sealed class PortraitAppear
    {
        public bool Active;
        public float Age;
        public float Delay;
        public float Duration;
    }

    // 颜色规范：红=物理、蓝=魔法、白=真实
    private static readonly Color PhysicalColor = new(1.0f, 0.24f, 0.32f, 1f);
    private static readonly Color MagicalColor = new(0.28f, 0.68f, 1.0f, 1f);
    private static readonly Color TrueColor = new(1.0f, 0.99f, 0.94f, 1f);
    private static readonly Color HealColor = new(0.22f, 0.86f, 0.5f, 1f);
    private static readonly Color ManaColor = new(0.42f, 0.7f, 1.0f, 1f);
    private static readonly Color GoldColor = new(1.0f, 0.82f, 0.45f, 1f);
    private static readonly Color LowHpColor = new(1.0f, 0.2f, 0.3f, 1f);
    private static readonly Color OutlineColor = new(0.11f, 0.055f, 0.14f, 0.96f);

    /// <summary>贴近型（近战/轻推）对敌技能效果键；其余对敌技能按「原地施法」处理。</summary>
    private static readonly HashSet<string> CloseRangeSkillEffects = new()
    {
        "ysn_q", // 新星冲刺
        "ltj_q", // 暴怒
        "ltj_e", // 断骨剑
        "lm_q",  // 剑舞
        "lm_w",  // 月光剑
        "zf_q",  // 一秒十三刀
    };

    private static readonly Shader GrayShader = new()
    {
        Code = """
            shader_type canvas_item;
            void fragment() {
                vec4 c = texture(TEXTURE, UV);
                float g = dot(c.rgb, vec3(0.299, 0.587, 0.114));
                float gc = clamp(g * 0.88 + 0.08, 0.0, 1.0);
                COLOR = vec4(vec3(gc), c.a) * COLOR;
            }
            """,
    };

    private ShaderMaterial? _grayMaterial;

    private Control? _root;
    private TextureRect? _selfPortrait;
    private TextureRect? _enemyPortrait;

    private readonly List<BurstFx> _bursts = new();
    private readonly List<FloatFx> _floats = new();
    private readonly List<GhostFx> _ghosts = new();
    private readonly List<PopupFx> _popups = new();
    private readonly PortraitHit _selfHit = new();
    private readonly PortraitHit _enemyHit = new();
    private readonly PortraitAppear _selfAppear = new();
    private readonly PortraitAppear _enemyAppear = new();

    // 低血量状态
    private bool _lowSelf;
    private bool _lowEnemy;
    private float _time;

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
                TriggerPortraitHit(onSelf, new Color(1.0f, 0.42f, 0.42f), 1.0f, 0.34f, jitter: 1f);
                StartShake(Mathf.Clamp(0.62f + amount / 34f, 0.65f, 1.45f));
                StartFlash(new Color(color.R, color.G, color.B, 1f), 0.10f, 0.16f);
                break;

            case DamageType.Magical:
                AddBurst(FxKind.MagicalBurst, center, color, size, 0.55f);
                TriggerPortraitHit(onSelf, new Color(0.52f, 0.78f, 1.0f), 1.0f, 0.34f, jitter: 0.8f);
                StartShake(Mathf.Clamp(0.58f + amount / 38f, 0.6f, 1.3f));
                StartFlash(new Color(color.R, color.G, color.B, 1f), 0.10f, 0.18f);
                break;

            default:
                AddBurst(FxKind.TrueShockwave, center, color, size, 0.58f);
                TriggerPortraitHit(onSelf, new Color(1.0f, 0.98f, 0.9f), 1.25f, 0.4f, jitter: 1.2f);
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

    /// <summary>魔力恢复：蓝色 +N 浮字（道具/技能回复魔力时调用）。</summary>
    public void PlayMana(bool onSelf, int delta)
    {
        if (delta <= 0) return;
        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center + new Vector2(onSelf ? -24f : 24f, 12f), $"+{delta}", "魔力", ManaColor, 38, 0.08f);
        AddBurst(FxKind.HealGlow, center, ManaColor, 60f, 0.5f, 0.05f);
    }

    /// <summary>闪避：浅青色「闪避」文字与风痕。</summary>
    public void PlayDodge(bool onSelf)
    {
        Vector2 center = PortraitCenter(onSelf);
        SpawnFloatText(center, "闪避", "", new Color(0.72f, 0.94f, 1.0f, 1f), 38, 0f);
        AddBurst(FxKind.DodgeFlash, center, new Color(0.72f, 0.94f, 1.0f, 1f), 74f, 0.38f);
    }

    /// <summary>普攻：短突进残影 + 挥击弧光 + 命中闪白 + 受击抖动。</summary>
    public void PlayBasicAttack(bool attackerOnSelf, bool hit)
    {
        bool targetOnSelf = !attackerOnSelf;
        Vector2 from = PortraitCenter(attackerOnSelf);
        Vector2 to = PortraitCenter(targetOnSelf);
        Vector2 dir = to - from;
        float dist = dir.Length();
        if (dist > 1f) dir /= dist;

        var tex = attackerOnSelf ? _selfPortrait?.Texture : _enemyPortrait?.Texture;
        if (tex is not null)
        {
            var rect = PortraitRect(attackerOnSelf);
            Vector2 end = from + dir * Mathf.Min(dist * 0.42f, 230f);
            SpawnGhost(tex, from, end, rect.Size, 0.38f, 0f, 1.0f, 1.06f, 0f, 0f, 1f, 1f, pingPong: true, tailFade: true);
        }

        AddBurst(FxKind.BasicSlash, to, new Color(1.0f, 0.84f, 0.88f, 1f), 92f, 0.34f, 0.13f);
        if (hit)
        {
            TriggerPortraitHit(targetOnSelf, new Color(1.0f, 0.97f, 0.97f), 1.05f, 0.34f, delay: 0.14f, jitter: 1.15f);
            StartShake(0.42f);
        }
    }

    /// <summary>技能施放：自身增益 / 贴近对敌 / 原地对敌三种表现分支。</summary>
    public void PlaySkillCast(bool casterOnSelf, SkillDefinition skill, Texture2D? icon)
    {
        if (skill.Target != SkillTarget.Enemy)
        {
            PlaySelfSkill(casterOnSelf);
            return;
        }

        bool targetOnSelf = !casterOnSelf;
        Vector2 casterCenter = PortraitCenter(casterOnSelf);
        Vector2 targetCenter = PortraitCenter(targetOnSelf);

        if (CloseRangeSkillEffects.Contains(skill.Effect))
        {
            // 贴近：轻推角色图标靠近目标 → 目标红圈高亮 → 命中压暗背景 10% + 短震
            var tex = casterOnSelf ? _selfPortrait?.Texture : _enemyPortrait?.Texture;
            Vector2 dir = targetCenter - casterCenter;
            float dist = dir.Length();
            if (dist > 1f) dir /= dist;
            if (tex is not null)
            {
                var rect = PortraitRect(casterOnSelf);
                Vector2 end = targetCenter - dir * 58f;
                SpawnGhost(tex, casterCenter, end, rect.Size, 0.38f, 0f, 1.0f, 1.07f, 0f, 0f, 1f, 1f, pingPong: true, tailFade: true);
            }
            AddBurst(FxKind.TargetRedRing, targetCenter, new Color(1f, 0.22f, 0.32f, 1f), 60f, 0.6f, 0.08f);
            AddBurst(FxKind.MeleeImpact, targetCenter, new Color(1f, 0.36f, 0.48f, 1f), 86f, 0.46f, 0.18f);
            AddBurst(FxKind.DimFlash, targetCenter, Colors.Black, 10f, 0.22f, 0.18f);
            TriggerPortraitHit(targetOnSelf, new Color(1f, 0.86f, 0.88f), 1.15f, 0.36f, delay: 0.18f, jitter: 1.2f);
            StartShake(0.55f);
        }
        else
        {
            // 原地：目标锁定/落点预警 → 技能图标弹道 → 延迟爆发命中
            AddBurst(FxKind.TargetLockReticle, targetCenter, new Color(1f, 0.5f, 0.34f, 1f), 58f, 0.52f, 0f);
            if (icon is not null)
                SpawnGhost(icon, casterCenter, targetCenter, new Vector2(52f, 52f), 0.30f, 0.18f, 1.05f, 0.78f, 0f, 1.6f, 1f, 1f, arcHeight: 0f, tailFade: true);
            AddBurst(FxKind.RangedImpact, targetCenter, new Color(0.56f, 0.56f, 1f, 1f), 88f, 0.52f, 0.46f);
            TriggerPortraitHit(targetOnSelf, new Color(0.8f, 0.82f, 1f), 0.95f, 0.34f, delay: 0.46f, jitter: 0.8f);
        }
    }

    /// <summary>自身技能：脚下光环/上升粒子 → 身体高亮（状态图标由 BuffApplied 弹出）。</summary>
    public void PlaySelfSkill(bool onSelf)
    {
        Vector2 center = PortraitCenter(onSelf);
        Vector2 foot = center + new Vector2(0f, 40f);
        AddBurst(FxKind.SelfSkillRing, foot, GoldColor, 58f, 0.85f, 0.02f);
        AddBurst(FxKind.BodyHighlight, center, new Color(1f, 0.94f, 0.72f, 1f), 58f, 0.55f, 0.14f);
        TriggerPortraitHit(onSelf, new Color(1f, 0.96f, 0.78f), 0.65f, 0.55f, delay: 0.14f, jitter: 0f);
    }

    /// <summary>按技能 ID 播放施法表现（供事件接入或按 ID 调试复用）。</summary>
    public void PlaySkillCastById(bool casterOnSelf, int skillId, int casterHeroId)
    {
        var catalog = GameDataCatalog.LoadDefault();
        if (!catalog.Skills.TryGetValue(skillId, out var skill)) return;
        Texture2D? icon = null;
        if (casterHeroId != 0)
        {
            var hero = catalog.GetHero(casterHeroId);
            foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
            {
                var s = catalog.GetSkill(hero, slot);
                if (s is null || s.Id != skillId) continue;
                icon = LoadTexture(Net.SkillIcon(casterHeroId, slot));
                break;
            }
        }
        PlaySkillCast(casterOnSelf, skill, icon);
    }

    /// <summary>道具使用：图标飞向目标 → 目标包裹光效（数值跳字由治疗/魔力事件呈现）。</summary>
    public void PlayItemUse(bool onSelf, ItemDefinition item, Vector2 originRel) => PlayItemUseById(onSelf, item.Id, originRel);

    public void PlayItemUseById(bool onSelf, int itemId, Vector2 originRel)
    {
        Vector2 target = PortraitCenter(onSelf);
        var tex = LoadTexture(Net.ItemIcon(itemId));
        if (tex is not null)
            SpawnGhost(tex, originRel, target, new Vector2(46f, 46f), 0.36f, 0f, 1.15f, 0.82f, 0f, 0f, 1f, 1f, arcHeight: -38f, tailFade: true);
        AddBurst(FxKind.ItemWrapGlow, target, new Color(0.5f, 0.95f, 0.75f, 1f), 72f, 0.62f, 0.34f);
        TriggerPortraitHit(onSelf, new Color(0.72f, 1f, 0.84f), 0.45f, 0.4f, delay: 0.38f, jitter: 0f);
    }

    /// <summary>穿戴装备：装备图标飞入角色 → 轮廓闪光。</summary>
    public void PlayEquip(bool onSelf, int itemId, Vector2 originRel)
    {
        Vector2 target = PortraitCenter(onSelf);
        var tex = LoadTexture(Net.ItemIcon(itemId));
        if (tex is not null)
            SpawnGhost(tex, originRel, target, new Vector2(44f, 44f), 0.38f, 0f, 1.12f, 0.84f, 0f, 0f, 1f, 1f, arcHeight: -34f, tailFade: true);
        AddBurst(FxKind.EquipFlash, target, GoldColor, 54f, 0.58f, 0.36f);
        TriggerPortraitHit(onSelf, new Color(1f, 0.95f, 0.72f), 0.62f, 0.48f, delay: 0.36f, jitter: 0f);
    }

    /// <summary>属性变化浮字（穿戴装备后显示）</summary>
    public void PlayStatChanges(bool onSelf, ItemDefinition item)
    {
        var s = item.Stats;
        var parts = new List<string>();
        if (s.Atk != 0) parts.Add($"攻击{(s.Atk > 0 ? "+" : "")}{s.Atk}");
        if (s.Def != 0) parts.Add($"护甲{(s.Def > 0 ? "+" : "")}{s.Def}");
        if (s.Adf != 0) parts.Add($"魔抗{(s.Adf > 0 ? "+" : "")}{s.Adf}");
        if (s.Xdl != 0) parts.Add($"行动{(s.Xdl > 0 ? "+" : "")}{s.Xdl}");
        if (s.Mpp != 0) parts.Add($"回蓝{(s.Mpp > 0 ? "+" : "")}{s.Mpp}");
        if (s.Hpp != 0) parts.Add($"回血{(s.Hpp > 0 ? "+" : "")}{s.Hpp}");
        if (s.Adp != 0) parts.Add($"物穿+{s.Adp * 100:0}%");
        if (s.App != 0) parts.Add($"魔穿+{s.App * 100:0}%");
        if (parts.Count == 0) return;

        Vector2 center = PortraitCenter(onSelf);
        string first = parts[0];
        string second = parts.Count > 1 ? string.Join("  ", parts.GetRange(1, parts.Count - 1)) : "";
        SpawnFloatText(center + new Vector2(0f, 26f), first, second, GoldColor, 30, 0.24f);
    }

    /// <summary>状态图标弹出（图标带 tooltip，不显示技能/状态名称文字）</summary>
    public void PlayStatusPopup(bool onSelf, Texture2D? icon, string tooltip)
    {
        if (icon is null) return;
        var node = new TextureRect
        {
            Texture = icon,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = tooltip,
            Size = new Vector2(38f, 38f),
        };
        AddChild(node);
        Vector2 center = PortraitCenter(onSelf);
        int n = _popups.Count;
        Vector2 start = center + new Vector2((onSelf ? -1f : 1f) * (40f + 20f * (n % 2)), -30f - 10f * (n % 3));
        _popups.Add(new PopupFx
        {
            Node = node,
            Center = start,
            Age = 0f,
            Delay = 0.12f + 0.06f * (n % 3),
            Duration = 1.5f,
        });
    }

    /// <summary>换人：旧角色残影淡出 → 新角色落位亮相 + 光柱；清除阵亡灰化/碎裂状态。</summary>
    public void PlaySwitch(bool onSelf, Texture2D? oldTexture)
    {
        var portrait = onSelf ? _selfPortrait : _enemyPortrait;
        var appear = onSelf ? _selfAppear : _enemyAppear;
        var hit = onSelf ? _selfHit : _enemyHit;
        var rect = PortraitRect(onSelf);
        Vector2 center = rect.GetCenter();

        if (oldTexture is not null)
            SpawnGhost(oldTexture, center, center + new Vector2(0f, -10f), rect.Size, 0.3f, 0f, 1.0f, 1.1f, 0f, 0f, 1f, 0f);

        if (portrait is not null && IsInstanceValid(portrait))
        {
            if (onSelf)
                portrait.Material = null; // 清除阵亡灰化
            portrait.Rotation = 0f;
            portrait.Scale = Vector2.One;
            portrait.Modulate = Colors.White;
        }
        hit.Active = false;

        appear.Active = true;
        appear.Age = 0f;
        appear.Delay = 0.18f;
        appear.Duration = 0.48f;

        AddBurst(FxKind.SwitchPillar, center, new Color(1f, 0.72f, 0.84f, 1f), 56f, 0.84f, 0.16f);
    }

    /// <summary>低血量状态（图标外圈红色呼吸光环）</summary>
    public void SetHealth(bool onSelf, int hp, int maxHp, bool alive)
    {
        bool low = alive && maxHp > 0 && hp > 0 && hp <= maxHp * 0.3f;
        if (onSelf) _lowSelf = low;
        else _lowEnemy = low;
    }

    /// <summary>英雄阵亡：残影淡出；我方灰化，敌方碎裂/黑烟。</summary>
    public void PlayDeath(bool onSelf)
    {
        var portrait = onSelf ? _selfPortrait : _enemyPortrait;
        var rect = PortraitRect(onSelf);
        Vector2 center = rect.GetCenter();
        var tex = portrait?.Texture;
        if (tex is not null)
            SpawnGhost(tex, center, center + new Vector2(0f, -12f), rect.Size, 0.95f, 0f, 1.0f, 1.12f, 0f, 0.05f, 1f, 0f,
                tint: new Color(1f, 0.86f, 0.9f, 1f));

        SpawnFloatText(center + new Vector2(0, -26), "阵亡", "", new Color(0.95f, 0.25f, 0.36f, 1f), 40, 0.12f);
        AddBurst(FxKind.DeathBurst, center, new Color(0.9f, 0.22f, 0.32f, 1f), 112f, 0.75f);

        if (onSelf)
        {
            // 我方灰化（直到换人 PlaySwitch 清除）
            _grayMaterial ??= new ShaderMaterial { Shader = GrayShader };
            if (portrait is not null && IsInstanceValid(portrait))
            {
                portrait.Material = _grayMaterial;
                portrait.Modulate = new Color(0.88f, 0.88f, 0.9f, 1f);
            }
            _selfHit.Active = false;
        }
        else
        {
            AddBurst(FxKind.DeathShatter, center, new Color(0.85f, 0.7f, 0.8f, 1f), 62f, 1.05f, 0.04f);
            AddBurst(FxKind.BlackSmoke, center, new Color(0.08f, 0.06f, 0.1f, 1f), 66f, 1.3f, 0.1f);
            if (portrait is not null && IsInstanceValid(portrait))
                portrait.Modulate = new Color(0.36f, 0.3f, 0.38f, 1f);
            _enemyHit.Active = false;
        }

        StartShake(1.15f);
        StartFlash(new Color(0.55f, 0.12f, 0.2f, 1f), 0.14f, 0.28f);
    }

    // ==================== 生成与控制 ====================

    private static Texture2D? LoadTexture(string path) =>
        !string.IsNullOrEmpty(path) && ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;

    private Rect2 PortraitRect(bool onSelf)
    {
        var portrait = onSelf ? _selfPortrait : _enemyPortrait;
        if (portrait is null || !IsInstanceValid(portrait))
            return new Rect2(Size * 0.5f - new Vector2(48f, 48f), new Vector2(96f, 96f));
        Rect2 g = portrait.GetGlobalRect();
        return new Rect2(g.Position - GetGlobalRect().Position, g.Size);
    }

    private Vector2 PortraitCenter(bool onSelf) => PortraitRect(onSelf).GetCenter();

    private void AddBurst(FxKind kind, Vector2 origin, Color color, float size, float duration, float delay = 0f)
    {
        if (_bursts.Count >= 64) _bursts.RemoveAt(0);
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

    private void SpawnGhost(Texture2D tex, Vector2 from, Vector2 to, Vector2 size, float duration, float delay,
        float startScale = 1f, float endScale = 1f, float startRot = 0f, float endRot = 0f,
        float alphaFrom = 1f, float alphaTo = 1f, float arcHeight = 0f, bool pingPong = false, bool tailFade = false,
        Color? tint = null)
    {
        var node = new TextureRect
        {
            Texture = tex,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            Size = size,
            Visible = delay <= 0f,
        };
        AddChild(node);
        _ghosts.Add(new GhostFx
        {
            Node = node,
            From = from,
            To = to,
            Size = size,
            Duration = duration,
            Delay = delay,
            StartScale = startScale,
            EndScale = endScale,
            StartRot = startRot,
            EndRot = endRot,
            AlphaFrom = alphaFrom,
            AlphaTo = alphaTo,
            ArcHeight = arcHeight,
            PingPong = pingPong,
            TailFade = tailFade,
            Tint = tint ?? Colors.White,
        });
    }

    private void TriggerPortraitHit(bool onSelf, Color flashColor, float power, float duration,
        float delay = 0f, float jitter = 0f)
    {
        var h = onSelf ? _selfHit : _enemyHit;
        h.Portrait = onSelf ? _selfPortrait : _enemyPortrait;
        h.FlashColor = flashColor;
        h.Power = power;
        h.Duration = duration;
        h.Delay = delay;
        h.Jitter = jitter;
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
        _time += dt;
        bool redraw = false;

        UpdateGhosts(dt);
        UpdatePopups(dt);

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

        if (_flashAge < _flashDuration)
        {
            _flashAge += dt;
            redraw = true;
        }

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

        UpdateAppear(true, _selfAppear, dt);
        UpdateAppear(false, _enemyAppear, dt);
        if (!_selfAppear.Active) UpdatePortraitHit(_selfHit, dt);
        if (!_enemyAppear.Active) UpdatePortraitHit(_enemyHit, dt);
        UpdateShake(dt);

        if (_lowSelf || _lowEnemy) redraw = true;

        if (redraw) QueueRedraw();
    }

    private void UpdateGhosts(float dt)
    {
        if (_ghosts.Count == 0) return;
        for (int i = _ghosts.Count - 1; i >= 0; i--)
        {
            var g = _ghosts[i];
            g.Age += dt;
            if (!IsInstanceValid(g.Node))
            {
                _ghosts.RemoveAt(i);
                continue;
            }
            if (g.Age < g.Delay)
            {
                g.Node.Visible = false;
                continue;
            }
            g.Node.Visible = true;
            float tt = Mathf.Clamp((g.Age - g.Delay) / g.Duration, 0f, 1f);
            float e = 1f - Mathf.Pow(1f - tt, 3f);
            Vector2 pos;
            float sc;
            float rot;
            if (g.PingPong)
            {
                float q = Mathf.Sin(tt * Mathf.Pi);
                pos = g.From.Lerp(g.To, q);
                sc = Mathf.Lerp(g.StartScale, g.EndScale, q);
                rot = Mathf.Lerp(g.StartRot, g.EndRot, q) + g.Spin * tt;
            }
            else
            {
                pos = g.From.Lerp(g.To, e);
                pos.Y += g.ArcHeight * Mathf.Sin(tt * Mathf.Pi);
                sc = Mathf.Lerp(g.StartScale, g.EndScale, e);
                rot = Mathf.Lerp(g.StartRot, g.EndRot, e) + g.Spin * tt;
            }

            float alpha;
            if (g.TailFade)
                alpha = tt < 0.78f
                    ? Mathf.Lerp(g.AlphaFrom, g.AlphaTo, tt / 0.78f)
                    : Mathf.Lerp(g.AlphaTo, 0f, (tt - 0.78f) / 0.22f);
            else
                alpha = Mathf.Lerp(g.AlphaFrom, g.AlphaTo, tt);

            g.Node.Size = g.Size;
            g.Node.PivotOffset = g.Size * 0.5f;
            g.Node.Position = pos - g.Size * 0.5f;
            g.Node.Scale = new Vector2(sc, sc);
            g.Node.Rotation = rot;
            g.Node.Modulate = new Color(g.Tint.R, g.Tint.G, g.Tint.B, Mathf.Clamp(alpha * g.Tint.A, 0f, 1f));

            if (tt >= 1f)
            {
                g.Node.QueueFree();
                _ghosts.RemoveAt(i);
            }
        }
    }

    private void UpdatePopups(float dt)
    {
        if (_popups.Count == 0) return;
        for (int i = _popups.Count - 1; i >= 0; i--)
        {
            var p = _popups[i];
            if (!IsInstanceValid(p.Node))
            {
                _popups.RemoveAt(i);
                continue;
            }
            p.Age += dt;
            if (p.Age < p.Delay)
            {
                p.Node.Visible = false;
                continue;
            }
            p.Node.Visible = true;
            float t = Mathf.Clamp((p.Age - p.Delay) / p.Duration, 0f, 1f);

            float pop;
            if (t < 0.18f)
            {
                float k = t / 0.18f;
                pop = Mathf.Lerp(0.2f, 1.18f, 1f - Mathf.Pow(1f - k, 3f));
            }
            else
            {
                float k = Mathf.Clamp((t - 0.18f) / 0.2f, 0f, 1f);
                pop = Mathf.Lerp(1.18f, 1.0f, 1f - Mathf.Pow(1f - k, 3f));
            }

            float rise = 18f * (1f - Mathf.Pow(1f - t, 2f));
            float alpha = t < 0.72f ? 1f : 1f - (t - 0.72f) / 0.28f;
            Vector2 size = p.Node.Size;
            p.Node.PivotOffset = size * 0.5f;
            p.Node.Scale = new Vector2(pop, pop);
            p.Node.Position = new Vector2(p.Center.X, p.Center.Y - rise) - size * 0.5f;
            p.Node.Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(alpha, 0f, 1f));

            if (t >= 1f)
            {
                p.Node.QueueFree();
                _popups.RemoveAt(i);
            }
        }
    }

    private void UpdateAppear(bool onSelf, PortraitAppear a, float dt)
    {
        if (!a.Active) return;
        var p = onSelf ? _selfPortrait : _enemyPortrait;
        if (p is null || !IsInstanceValid(p))
        {
            a.Active = false;
            return;
        }
        a.Age += dt;
        if (a.Age < a.Delay)
        {
            p.Modulate = new Color(1f, 1f, 1f, 0f);
            return;
        }
        float t = Mathf.Clamp((a.Age - a.Delay) / a.Duration, 0f, 1f);
        float e = 1f - Mathf.Pow(1f - t, 3f);
        float sc = Mathf.Lerp(0.62f, 1.0f, e);
        float alpha = Mathf.Clamp(t / 0.45f, 0f, 1f);
        p.PivotOffset = p.Size * 0.5f;
        p.Scale = new Vector2(sc, sc);
        p.Rotation = Mathf.Sin(t * Mathf.Pi) * 0.05f;
        p.Modulate = new Color(1f, 1f, 1f, alpha);

        if (t >= 1f)
        {
            a.Active = false;
            p.Scale = Vector2.One;
            p.Rotation = 0f;
            p.Modulate = Colors.White;
        }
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

        if (h.Delay > 0f)
        {
            h.Delay -= dt;
            if (h.Delay > 0f) return;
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

        float bump = Mathf.Sin(Mathf.Min(u / 0.58f, 1f) * Mathf.Pi);
        float scale = 1f + 0.15f * bump * h.Power;
        float jitter = h.Jitter > 0f ? Mathf.Sin(h.Age * 88f) * 0.03f * h.Jitter * Mathf.Pow(1f - u, 1.5f) : 0f;
        float rot = h.Sign * 0.06f * bump * h.Power + jitter;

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

        // 命中压暗背景 10%（在其它特效之前）
        foreach (var b in _bursts)
        {
            if (b.Kind != FxKind.DimFlash || b.Age < b.Delay) continue;
            float u = Mathf.Clamp((b.Age - b.Delay) / b.Duration, 0f, 1f);
            Vector2 area = Size.X > 1f ? Size : GetViewportRect().Size;
            DrawRect(new Rect2(Vector2.Zero, area), new Color(0f, 0f, 0f, 0.10f * Mathf.Pow(1f - u, 2f)), true);
        }

        foreach (var b in _bursts)
        {
            if (b.Kind == FxKind.DimFlash) continue;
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
                case FxKind.BasicSlash:
                    DrawBasicSlash(b, u);
                    break;
                case FxKind.TargetRedRing:
                    DrawTargetRedRing(b, u);
                    break;
                case FxKind.MeleeImpact:
                    DrawMeleeImpact(b, u);
                    break;
                case FxKind.TargetLockReticle:
                    DrawTargetLockReticle(b, u);
                    break;
                case FxKind.RangedImpact:
                    DrawRangedImpact(b, u);
                    break;
                case FxKind.SelfSkillRing:
                    DrawSelfSkillRing(b, u);
                    break;
                case FxKind.BodyHighlight:
                    DrawBodyHighlight(b, u);
                    break;
                case FxKind.ItemWrapGlow:
                    DrawItemWrapGlow(b, u);
                    break;
                case FxKind.EquipFlash:
                    DrawEquipFlash(b, u);
                    break;
                case FxKind.SwitchPillar:
                    DrawSwitchPillar(b, u);
                    break;
                case FxKind.DeathShatter:
                    DrawDeathShatter(b, u);
                    break;
                case FxKind.BlackSmoke:
                    DrawBlackSmoke(b, u);
                    break;
            }
        }

        // 低血量红色呼吸光环（图标外圈）
        if (_lowSelf) DrawLowHpRing(true);
        if (_lowEnemy) DrawLowHpRing(false);
    }

    private static Vector2 Dir(float angle) => new(Mathf.Cos(angle), Mathf.Sin(angle));

    private void DrawRoundedOutline(Rect2 rect, float radius, Color color, float width)
    {
        float r = Mathf.Min(radius, Mathf.Min(rect.Size.X, rect.Size.Y) * 0.5f);
        Vector2 tl = rect.Position + new Vector2(r, r);
        Vector2 tr = new Vector2(rect.End.X - r, rect.Position.Y + r);
        Vector2 br = new Vector2(rect.End.X - r, rect.End.Y - r);
        Vector2 bl = new Vector2(rect.Position.X + r, rect.End.Y - r);
        DrawLine(new Vector2(tl.X, rect.Position.Y), new Vector2(tr.X, rect.Position.Y), color, width, true);
        DrawLine(new Vector2(br.X, rect.End.Y), new Vector2(bl.X, rect.End.Y), color, width, true);
        DrawLine(new Vector2(rect.Position.X, tl.Y), new Vector2(rect.Position.X, bl.Y), color, width, true);
        DrawLine(new Vector2(rect.End.X, tr.Y), new Vector2(rect.End.X, br.Y), color, width, true);
        DrawArc(tl, r, Mathf.Pi, Mathf.Pi * 1.5f, 10, color, width, true);
        DrawArc(tr, r, Mathf.Pi * 1.5f, Mathf.Tau, 10, color, width, true);
        DrawArc(br, r, 0f, Mathf.Pi * 0.5f, 10, color, width, true);
        DrawArc(bl, r, Mathf.Pi * 0.5f, Mathf.Pi, 10, color, width, true);
    }

    private void DrawLowHpRing(bool onSelf)
    {
        var rect = PortraitRect(onSelf);
        if (rect.Size.X < 1f) return;
        // 低频呼吸（约 0.35Hz），不高频闪烁
        float breath = 0.5f + 0.5f * Mathf.Sin(_time * 2.2f);
        var ringRect = rect.Grow(7f);
        Color glow = new(LowHpColor.R, LowHpColor.G, LowHpColor.B, 0.16f + 0.2f * breath);
        Color crisp = new(LowHpColor.R, LowHpColor.G, LowHpColor.B, 0.42f + 0.36f * breath);
        DrawRoundedOutline(ringRect, 16f, glow, 10f);
        DrawRoundedOutline(ringRect, 16f, crisp, 3.2f);
        DrawRoundedOutline(rect.Grow(3f), 12f, new Color(1f, 0.45f, 0.5f, 0.1f + 0.16f * breath), 2f);
    }

    private void DrawBasicSlash(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.2f);
        float alpha = Mathf.Pow(fade, 1.25f);
        Color c = b.Color;

        float radius = b.Size * (0.42f + 0.34f * e);
        float start = -2.2f + 2.4f * e;
        float span = 1.7f;
        DrawArc(b.Origin, radius, start, start + span, 24,
            new Color(0.16f, 0.05f, 0.1f, alpha * 0.35f), 14f * fade + 3f, true);
        DrawArc(b.Origin, radius, start, start + span, 24,
            new Color(c.R, c.G, c.B, alpha * 0.9f), 8f * fade + 2f, true);
        DrawArc(b.Origin, radius * 0.97f, start + 0.16f, start + span - 0.16f, 22,
            new Color(1f, 0.97f, 0.97f, alpha), 3f * fade + 1.2f, true);

        for (int i = 0; i < 3; i++)
        {
            float a = start + span * (0.28f + 0.22f * i);
            var d = Dir(a);
            DrawLine(b.Origin + d * (radius - 20f), b.Origin + d * (radius + 6f),
                new Color(1f, 0.9f, 0.93f, alpha * 0.7f), 2.2f, true);
        }
    }

    private void DrawTargetRedRing(BurstFx b, float u)
    {
        float fade = 1f - u;
        float pulse = 0.75f + 0.25f * Mathf.Sin(u * 22f);
        float alpha = Mathf.Pow(fade, 0.9f) * pulse;
        float radius = b.Size * (0.84f + 0.1f * Mathf.Sin(u * Mathf.Pi));
        Color c = b.Color;

        DrawArc(b.Origin, radius, 0f, Mathf.Tau, 48, new Color(c.R, c.G, c.B, alpha * 0.32f), 12f, true);
        DrawArc(b.Origin, radius, 0f, Mathf.Tau, 48, new Color(1f, 0.32f, 0.42f, Mathf.Min(1f, alpha)), 4.2f, true);
        DrawArc(b.Origin, radius * 0.86f, 0f, Mathf.Tau, 40, new Color(1f, 0.5f, 0.56f, alpha * 0.55f), 2.2f, true);

        for (int i = 0; i < 4; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 4f + u * 0.8f;
            var d = Dir(a);
            DrawLine(b.Origin + d * radius * 0.9f, b.Origin + d * radius * 1.16f,
                new Color(1f, 0.36f, 0.46f, Mathf.Min(1f, alpha)), 4f, true);
        }
    }

    private void DrawMeleeImpact(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.4f);
        float alpha = Mathf.Pow(fade, 1.2f);
        Color c = b.Color;

        DrawArc(b.Origin, b.Size * (0.18f + 0.85f * e), 0f, Mathf.Tau, 44,
            new Color(0.16f, 0.04f, 0.09f, alpha * 0.4f), 14f * fade + 3f, true);
        DrawArc(b.Origin, b.Size * (0.18f + 0.8f * e), 0f, Mathf.Tau, 44,
            new Color(c.R, c.G, c.B, alpha), 6.5f * fade + 1.8f, true);

        for (int i = 0; i < 8; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 8f;
            var d = Dir(a);
            float len = b.Size * (i % 2 == 0 ? 0.95f : 0.62f) * (0.3f + 0.75f * e);
            DrawLine(b.Origin + d * b.Size * 0.12f, b.Origin + d * len,
                new Color(1f, 0.82f, 0.86f, alpha), 3.8f * fade + 1.2f, true);
        }
        DrawCircle(b.Origin, b.Size * 0.22f * fade, new Color(1f, 0.92f, 0.94f, alpha * 0.75f));
    }

    private void DrawTargetLockReticle(BurstFx b, float u)
    {
        float fade = 1f - u;
        float inK = Mathf.Clamp(u / 0.16f, 0f, 1f);
        float alpha = inK * Mathf.Pow(fade, 0.8f);
        Color c = b.Color;
        float radius = b.Size * (1.08f - 0.3f * (1f - Mathf.Pow(1f - u, 2f)));

        for (int i = 0; i < 4; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 4f + u * 1.8f;
            DrawArc(b.Origin, radius, a, a + 1.05f, 14, new Color(c.R, c.G, c.B, alpha), 4.2f, true);
            DrawArc(b.Origin, radius * 0.72f, a + 0.18f, a + 0.92f, 10, new Color(1f, 0.78f, 0.62f, alpha * 0.75f), 2f, true);
        }
        Color lineCol = new(1f, 0.42f, 0.34f, alpha * 0.9f);
        DrawLine(b.Origin + new Vector2(-radius * 1.22f, 0f), b.Origin + new Vector2(-radius * 0.74f, 0f), lineCol, 2.6f, true);
        DrawLine(b.Origin + new Vector2(radius * 0.74f, 0f), b.Origin + new Vector2(radius * 1.22f, 0f), lineCol, 2.6f, true);
        DrawLine(b.Origin + new Vector2(0f, -radius * 1.22f), b.Origin + new Vector2(0f, -radius * 0.74f), lineCol, 2.6f, true);
        DrawLine(b.Origin + new Vector2(0f, radius * 0.74f), b.Origin + new Vector2(0f, radius * 1.22f), lineCol, 2.6f, true);
        DrawCircle(b.Origin, 3.4f, new Color(1f, 0.6f, 0.5f, alpha));
    }

    private void DrawRangedImpact(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.2f);
        float alpha = Mathf.Pow(fade, 1.15f);
        Color c = b.Color;

        float r = b.Size * (0.16f + 1.0f * e);
        DrawArc(b.Origin, r, 0f, Mathf.Tau, 48, new Color(0.05f, 0.05f, 0.18f, alpha * 0.32f), 13f * fade + 3f, true);
        DrawArc(b.Origin, r, 0f, Mathf.Tau, 48, new Color(c.R, c.G, c.B, alpha), 6f * fade + 1.8f, true);
        DrawArc(b.Origin, r * 0.68f, 0f, Mathf.Tau, 36, new Color(0.82f, 0.82f, 1f, alpha * 0.85f), 3f * fade + 1f, true);

        for (int i = 0; i < 10; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 10f;
            var d = Dir(a);
            float len = b.Size * (i % 2 == 0 ? 0.98f : 0.6f) * (0.25f + 0.8f * e);
            DrawLine(b.Origin + d * b.Size * 0.1f, b.Origin + d * len,
                new Color(0.86f, 0.84f, 1f, alpha * 0.9f), 3.4f * fade + 1.1f, true);
        }
        DrawCircle(b.Origin, b.Size * 0.24f * fade, new Color(0.9f, 0.88f, 1f, alpha * 0.75f));
    }

    private void DrawSelfSkillRing(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.15f);
        Color c = b.Color;

        DrawSetTransform(b.Origin, 0f, new Vector2(1f, 0.36f));
        float r1 = b.Size * (0.35f + 1.05f * e);
        DrawArc(Vector2.Zero, r1, 0f, Mathf.Tau, 44, new Color(c.R, c.G, c.B, alpha * 0.35f), 14f * fade + 4f, true);
        DrawArc(Vector2.Zero, r1, 0f, Mathf.Tau, 44, new Color(1f, 0.93f, 0.72f, alpha), 5f * fade + 1.5f, true);
        DrawArc(Vector2.Zero, r1 * 0.62f, 0f, Mathf.Tau, 36, new Color(1f, 0.97f, 0.86f, alpha * 0.8f), 3f * fade + 1f, true);
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);

        for (int i = 0; i < 10; i++)
        {
            float ph = (u * 1.25f + i * 0.13f) % 1f;
            float px = b.Origin.X + Mathf.Sin(i * 2.1f + u * 3f) * b.Size * 0.62f;
            float py = b.Origin.Y - 6f - (b.Size * 1.9f) * (1f - Mathf.Pow(1f - ph, 2f));
            float pa = alpha * (1f - ph) * 0.9f;
            float s = 3.2f * (1f - ph * 0.5f);
            DrawCircle(new Vector2(px, py), s, new Color(1f, 0.95f, 0.78f, pa));
            DrawLine(new Vector2(px - 3f, py), new Vector2(px + 3f, py), new Color(1f, 0.9f, 0.65f, pa * 0.8f), 1.4f, true);
        }
    }

    private void DrawBodyHighlight(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.1f);
        Color c = b.Color;

        float r = b.Size * (0.7f + 0.35f * e);
        DrawCircle(b.Origin, r, new Color(c.R, c.G, c.B, 0.12f * alpha));
        DrawCircle(b.Origin, r * 0.72f, new Color(1f, 0.98f, 0.88f, 0.16f * alpha));
        DrawArc(b.Origin, r, 0f, Mathf.Tau, 40, new Color(1f, 0.94f, 0.72f, alpha * 0.85f), 3.6f * fade + 1.2f, true);
    }

    private void DrawItemWrapGlow(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.15f);
        Color c = b.Color;

        DrawCircle(b.Origin, b.Size * (0.55f + 0.35f * e), new Color(c.R, c.G, c.B, 0.16f * alpha));
        DrawCircle(b.Origin, b.Size * (0.35f + 0.3f * e), new Color(1f, 1f, 0.92f, 0.14f * alpha));

        for (int i = 0; i < 2; i++)
        {
            DrawSetTransform(b.Origin, (i == 0 ? 0.35f : -0.4f) + u * 0.8f * (i == 0 ? 1f : -1f), new Vector2(1f, i == 0 ? 0.55f : 0.85f));
            float r = b.Size * (0.52f + 0.3f * e) * (i == 0 ? 1f : 0.82f);
            DrawArc(Vector2.Zero, r, 0.2f, 2.7f, 26, new Color(c.R, c.G, c.B, alpha * 0.9f), 4f * fade + 1.4f, true);
            DrawArc(Vector2.Zero, r, Mathf.Pi + 0.2f, Mathf.Pi + 2.7f, 26, new Color(1f, 0.98f, 0.88f, alpha * 0.7f), 2.4f * fade + 1f, true);
            DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
        }

        for (int i = 0; i < 8; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 8f + u * 2.6f;
            float rx = b.Size * 0.66f;
            float ry = b.Size * 0.5f;
            Vector2 p = b.Origin + new Vector2(Mathf.Cos(a) * rx, Mathf.Sin(a) * ry - 14f * e);
            DrawCircle(p, 3.2f * (1f - u * 0.4f), new Color(1f, 0.97f, 0.84f, alpha));
        }
    }

    private void DrawEquipFlash(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.2f);
        float alpha = Mathf.Pow(fade, 1.1f);
        Color c = b.Color;

        float half = b.Size * (0.9f + 0.28f * e);
        var rect = new Rect2(b.Origin - new Vector2(half, half), new Vector2(half * 2f, half * 2f));
        DrawRoundedOutline(rect, 14f, new Color(c.R, c.G, c.B, alpha * 0.35f), 10f * fade + 3f);
        DrawRoundedOutline(rect, 14f, new Color(1f, 0.93f, 0.72f, alpha), 4.2f * fade + 1.4f);
        DrawRoundedOutline(rect.Grow(-5f), 10f, new Color(1f, 1f, 0.94f, alpha * 0.75f), 1.8f);

        for (int i = 0; i < 4; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 4f + Mathf.Pi / 4f;
            var d = Dir(a);
            Vector2 p = b.Origin + d * half * 1.06f;
            float s = 8f * (1f - u * 0.5f);
            DrawLine(p - new Vector2(s, 0f), p + new Vector2(s, 0f), new Color(1f, 0.97f, 0.82f, alpha), 2.4f, true);
            DrawLine(p - new Vector2(0f, s), p + new Vector2(0f, s), new Color(1f, 0.97f, 0.82f, alpha), 2.4f, true);
        }
    }

    private void DrawSwitchPillar(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.15f);
        Color c = b.Color;

        float bottomY = b.Origin.Y + b.Size;
        float height = b.Size * 4.3f * Mathf.Clamp(u / 0.32f, 0f, 1f);

        float[] widths = { 58f, 38f, 20f, 8f };
        float[] alphas = { 0.14f, 0.20f, 0.32f, 0.72f };
        for (int i = 0; i < widths.Length; i++)
        {
            Color col = i == widths.Length - 1
                ? new Color(1f, 1f, 1f, alpha * alphas[i])
                : new Color(c.R, c.G, c.B, alpha * alphas[i]);
            DrawRect(new Rect2(b.Origin.X - widths[i] * 0.5f, bottomY - height, widths[i], height), col);
        }

        DrawSetTransform(new Vector2(b.Origin.X, bottomY - 4f), 0f, new Vector2(1f, 0.34f));
        float r = b.Size * (0.55f + 1.0f * e);
        DrawArc(Vector2.Zero, r, 0f, Mathf.Tau, 40, new Color(c.R, c.G, c.B, alpha * 0.75f), 5f * fade + 1.8f, true);
        DrawArc(Vector2.Zero, r * 0.65f, 0f, Mathf.Tau, 32, new Color(1f, 0.96f, 0.98f, alpha * 0.7f), 2.4f * fade + 1f, true);
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);

        for (int i = 0; i < 8; i++)
        {
            float ph = (u * 1.3f + i * 0.17f) % 1f;
            float px = b.Origin.X + Mathf.Sin(i * 2.3f + u * 4f) * 26f;
            float py = bottomY - height * (0.15f + 0.85f * ph);
            DrawCircle(new Vector2(px, py), 2.8f * (1f - ph * 0.4f), new Color(1f, 0.95f, 0.98f, alpha * (1f - ph) * 0.85f));
        }
    }

    private void DrawDeathShatter(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 0.9f);

        if (u < 0.32f)
        {
            float ca = (1f - u / 0.32f) * 0.85f;
            for (int i = 0; i < 7; i++)
            {
                float a = b.Seed + i * Mathf.Tau / 7f + 0.2f * Mathf.Sin(i * 3.1f);
                var d = Dir(a);
                Vector2 p0 = b.Origin + d * b.Size * 0.1f;
                Vector2 p1 = b.Origin + d * b.Size * (0.55f + 0.25f * Mathf.Sin(i * 1.7f));
                DrawLine(p0, p1, new Color(0.12f, 0.08f, 0.14f, ca), 3.2f, true);
                DrawLine(p0, p1, new Color(1f, 0.9f, 0.94f, ca * 0.6f), 1.2f, true);
            }
        }

        for (int i = 0; i < 11; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 11f + 0.18f * Mathf.Sin(i * 2.9f);
            var d = Dir(a);
            float dist = b.Size * (0.55f + 2.3f * e) * (i % 2 == 0 ? 1f : 0.72f);
            Vector2 c = b.Origin + d * dist + new Vector2(0f, (i % 2 == 0 ? 46f : 18f) * u * u);
            float drag = 10f + (i % 3) * 3.5f;
            if (dist < 1f) continue;
            Vector2 ux = d;
            Vector2 uy = new(-d.Y, d.X);
            float rot = 0.5f + u * (i % 2 == 0 ? 2.6f : -2.1f);
            Vector2 rux = ux * Mathf.Cos(rot) - uy * Mathf.Sin(rot);
            Vector2 ruy = ux * Mathf.Sin(rot) + uy * Mathf.Cos(rot);
            Vector2[] pts =
            {
                c + rux * drag + ruy * drag * 0.5f,
                c - rux * drag * 0.85f + ruy * drag * 0.55f,
                c - rux * drag * 0.6f - ruy * drag * 0.75f,
                c + rux * drag * 0.72f - ruy * drag * 0.45f,
            };
            Color fill = i % 3 == 0
                ? new Color(0.62f, 0.48f, 0.56f, alpha * 0.85f)
                : i % 3 == 1
                    ? new Color(0.3f, 0.24f, 0.32f, alpha * 0.9f)
                    : new Color(0.16f, 0.13f, 0.18f, alpha * 0.9f);
            DrawColoredPolygon(pts, fill);
            DrawLine(pts[0], pts[1], new Color(1f, 0.86f, 0.9f, alpha * 0.7f), 1.6f, true);
        }
    }

    private void DrawBlackSmoke(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2f);
        float alpha = Mathf.Pow(fade, 1.1f);
        Color c = b.Color;

        for (int i = 0; i < 9; i++)
        {
            float a = b.Seed + i * Mathf.Tau / 9f;
            var d = Dir(a);
            float ph = Mathf.Clamp(u * 1.3f - (i % 3) * 0.08f, 0f, 1f);
            float dist = b.Size * (0.3f + 0.75f * ph);
            Vector2 p = b.Origin + d * dist + new Vector2(Mathf.Sin(i * 2.7f + u * 3f) * 10f, -26f * ph);
            float rad = 14f + 20f * e + (i % 3) * 4f;
            DrawCircle(p, rad, new Color(c.R, c.G, c.B, alpha * (0.26f - (i % 3) * 0.04f)));
            DrawCircle(p + new Vector2(rad * 0.35f, -rad * 0.25f), rad * 0.62f, new Color(0.16f, 0.12f, 0.2f, alpha * 0.18f));
        }
        DrawCircle(b.Origin, b.Size * 0.42f * fade, new Color(0.04f, 0.03f, 0.06f, alpha * 0.4f));
    }

    // ==================== 原有绘制（伤害/治疗/阵亡/闪避） ====================

    private void DrawPhysicalSlash(BurstFx b, float u)
    {
        float fade = 1f - u;
        float e = 1f - Mathf.Pow(1f - u, 2.4f);
        float alpha = Mathf.Pow(fade, 1.35f);
        Color c = b.Color;

        for (int i = 0; i < 2; i++)
        {
            float ang = b.Seed * 0.35f + (i == 0 ? -0.7f : 0.78f);
            var dir = Dir(ang);
            var normal = new Vector2(-dir.Y, dir.X) * (i == 0 ? -6f : 6f);
            float half = b.Size * (0.78f + 0.34f * e);
            float sweep = Mathf.Lerp(-0.5f, 0.5f, e);
            Vector2 from = b.Origin + dir * half * (sweep - 0.55f) + normal;
            Vector2 to = b.Origin + dir * half * (sweep + 0.55f) + normal;

            DrawLine(from, to, new Color(0.16f, 0.05f, 0.1f, alpha * 0.32f), 15f * fade + 3f, true);
            DrawLine(from, to, new Color(c.R, c.G, c.B, alpha * 0.92f), 9f * fade + 2f, true);
            DrawLine(from, to, new Color(1f, 0.93f, 0.93f, alpha), 3.5f * fade + 1f, true);
        }

        DrawArc(b.Origin, b.Size * (0.22f + 0.88f * e), 0f, Mathf.Tau, 40,
            new Color(c.R, c.G, c.B, alpha * 0.85f), 5f * fade + 1.5f, true);
        DrawCircle(b.Origin, b.Size * 0.2f * fade, new Color(1f, 0.94f, 0.9f, alpha * 0.55f));

        int sparks = 10;
        for (int i = 0; i < sparks; i++)
        {
            float a = b.Seed + i * Mathf.Tau / sparks;
            var d = Dir(a);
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

        float outerR = b.Size * (0.22f + 0.95f * e);
        DrawArc(b.Origin, outerR, 0f, Mathf.Tau, 48, new Color(0.03f, 0.1f, 0.24f, alpha * 0.3f), 11f * fade + 3f, true);
        DrawArc(b.Origin, outerR, 0f, Mathf.Tau, 48, new Color(c.R, c.G, c.B, alpha), 5.5f * fade + 1.5f, true);
        DrawArc(b.Origin, b.Size * (0.1f + 0.55f * e), 0f, Mathf.Tau, 36,
            new Color(0.74f, 0.93f, 1f, alpha * 0.9f), 3f * fade + 1f, true);

        float glowK = Mathf.Sin(Mathf.Min(u / 0.62f, 1f) * Mathf.Pi);
        DrawCircle(b.Origin, b.Size * 0.34f * glowK, new Color(0.4f, 0.76f, 1f, alpha * 0.3f));

        int diamonds = 9;
        for (int i = 0; i < diamonds; i++)
        {
            float ang = b.Seed + i * Mathf.Tau / diamonds + u * 1.3f;
            var d = Dir(ang);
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

        for (int i = 0; i < 4; i++)
        {
            float a = b.Seed * 0.5f + i * Mathf.Tau / 4f + u * 0.4f;
            var d = Dir(a);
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
        DrawArc(b.Origin, ringR, 0f, Mathf.Tau, 56, new Color(0.14f, 0.07f, 0.16f, alpha * 0.42f), 15f * fade + 3f, true);
        DrawArc(b.Origin, ringR, 0f, Mathf.Tau, 56, new Color(c.R, c.G, c.B, alpha), 7f * fade + 2f, true);
        DrawArc(b.Origin, ringR * 0.72f, 0f, Mathf.Tau, 44, new Color(1f, 0.86f, 0.55f, alpha * 0.9f), 4f * fade + 1f, true);

        for (int i = 0; i < 8; i++)
        {
            float a = b.Seed * 0.35f + i * Mathf.Tau / 8f;
            var d = Dir(a);
            float len = b.Size * (i % 2 == 0 ? 1.08f : 0.68f) * (0.32f + 0.8f * e);
            Vector2 p0 = b.Origin + d * b.Size * 0.1f;
            Vector2 p1 = b.Origin + d * len;
            DrawLine(p0, p1, new Color(0.14f, 0.07f, 0.16f, alpha * 0.38f), 10f * fade + 2f, true);
            DrawLine(p0, p1, new Color(1f, 0.99f, 0.94f, alpha), 4.5f * fade + 1.5f, true);
        }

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
            var d = Dir(a);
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
            var d = Dir(a);
            Vector2 p0 = b.Origin + d * b.Size * (0.3f + 0.35f * e);
            Vector2 p1 = b.Origin + d * b.Size * (0.55f + 0.45f * e);
            DrawLine(p0, p1, new Color(c.R, c.G, c.B, alpha * 0.85f), 3f * fade + 1f, true);
        }
    }
}
