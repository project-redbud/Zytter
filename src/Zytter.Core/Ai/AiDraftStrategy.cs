using Zytter.Core.Data;

namespace Zytter.Core.Ai;

/// <summary>AI 禁选体系：主普攻 / 主技能。</summary>
public enum DraftStyle
{
    BasicAttack,
    Skill,
}

/// <summary>AI 禁选体系：主物理 / 主魔法。</summary>
public enum DraftDamageType
{
    Physical,
    Magical,
}

/// <summary>AI 本局禁选策略（玩什么队）。</summary>
public sealed record AiDraftPlan(DraftStyle Style, DraftDamageType Damage)
{
    public string DisplayName => (Style == DraftStyle.BasicAttack ? "主普攻" : "主技能")
                                 + "·" + (Damage == DraftDamageType.Physical ? "物理" : "魔法");

    public static IReadOnlyList<AiDraftPlan> All { get; } = new[]
    {
        new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Physical),
        new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Magical),
        new AiDraftPlan(DraftStyle.Skill, DraftDamageType.Physical),
        new AiDraftPlan(DraftStyle.Skill, DraftDamageType.Magical),
    };

    public override string ToString() => DisplayName;
}

/// <summary>英雄在禁选策略里的画像（按原版图鉴攻略与 AI 行动决策表标定）。</summary>
public sealed class HeroDraftProfile
{
    public int HeroId;
    public string Name = "";
    public double Basic;        // 0..1 偏普攻
    public double Skill;        // 0..1 偏技能（=1-Basic）
    public double Physical;     // 0..1 偏物理
    public double Magical;      // 0..1 偏魔法（=1-Physical）
    public double AntiBasic;    // 克制普攻（闪避普攻 / 物理免疫 / 物伤减免）
    public double AntiSkill;    // 克制技能（仅能普攻 / 免疫伤害 / 强控）
    public double AntiPhysical; // 抗物理
    public double AntiMagical;  // 抗魔法
    public double Control;      // 控制威胁
    public double Sustain;      // 续航/免疫/护盾
    public double Power;        // 攻略体系下的实战强度（0..1，含 AI 执行稳定性）
    public double DefNorm;      // 护甲归一
    public double AdfNorm;      // 魔抗归一
}

/// <summary>
/// AI 禁选策略大脑：
/// 1) 开局按剩余候选池/己方已有英雄/敌方已选克制关系，从四种体系（主普攻/主技能 × 主物理/主魔法）中选一套策略；
/// 2) BP 过程动态调整：当体系核心英雄被 Ban/被抢、或敌方连续拿到克制体系的英雄时自动换体系；
/// 3) 禁用优先 Ban「克制本方体系且不适合自己拿」的威胁（害怕谁），保留体系内高契合英雄；
/// 4) 选用按「体系契合度 + 面板强度 + 对敌方已选阵容的克制/互补」综合打分，不再只看面板强度。
/// </summary>
public static class AiDraftStrategy
{
    // ==================== 英雄画像 ====================

    public static HeroDraftProfile Profile(GameDataCatalog catalog, int heroId)
    {
        var h = catalog.GetHero(heroId);

        // 按原版「图鉴攻略」与 AiHeroPolicy 的实际执行方式手工标定 12 名英雄画像：
        // Basic/Skill = 主要伤害来源占比（普攻 / 技能），Physical = 物理伤害占比；
        // AntiBasic/AntiSkill = 克制普攻队/技能队的程度，AntiPhysical/AntiMagical = 抗物理/抗魔法；
        // Control = 控制威胁，Sustain = 续航/免疫/护盾，Power = 攻略体系下的实战强度（含执行稳定性）。
        var (basic, physical, antiBasic, antiSkill, antiPhysical, antiMagical, control, sustain, power) = heroId switch
        {
            // 奕阳（概率论）：靠个位数概率与行动力 9 打灼烧/暗影之刺，结晶 2 后烈日之箭必中；行动力装未成形前输出不稳定
            1 => (0.20, 0.15, 0.35, 0.35, 0.25, 0.45, 0.55, 0.35, 0.78),
            // 刘晓释（魔王）：双流派（软敌防御装秒杀 / 硬敌解放真名叠层），依赖对手类型，执行波动大
            2 => (0.55, 0.75, 0.45, 0.25, 0.50, 0.30, 0.20, 0.60, 0.52),
            // 杨圣诺（派大星）：万金油普攻战士，新星冲刺偷甲 1 回合并强化自身护甲，星辰陨落减魔抗
            3 => (0.80, 0.85, 0.55, 0.25, 0.55, 0.35, 0.15, 0.55, 0.60),
            // 罗天杰（闪现人）：纯物理普攻核心，闪现克普攻，攻击装 +7 成形后断骨剑爆发极高
            4 => (0.90, 0.95, 0.85, 0.25, 0.55, 0.20, 0.10, 0.35, 0.88),
            // 张枫（小李飞刀）：高耗蓝法核，审判之斩收割、风之结界控场、一秒十三刀灵活转魔法伤害
            5 => (0.15, 0.10, 0.15, 0.45, 0.15, 0.30, 0.75, 0.25, 0.64),
            // 郈与却（资本家）：R→W→普攻连招削甲，星月奇迹/云霄之巅吃蓝量，先入为主通常不用
            6 => (0.45, 0.35, 0.40, 0.30, 0.55, 0.45, 0.20, 0.45, 0.48),
            // 谢悠涵（青蛙少女）：天圆地方 + 洁净之灵交替，真实伤害无视防御；时光沙漏怕控制
            7 => (0.15, 0.05, 0.30, 0.55, 0.40, 0.55, 0.70, 0.55, 0.66),
            // 张可汐（冰雪女王）：冰之羽翼物理免疫、冰雪十字强控、汐之抉择永久成长；怕魔法输出且前两回合弱
            8 => (0.15, 0.10, 0.95, 0.30, 0.98, 0.45, 0.85, 0.60, 0.58),
            // 郑心予（团宠）：流星单数回合爆发、心源神域回血、予恋之花物免+封技；回蓝装成形后持续作战极强
            9 => (0.10, 0.10, 0.55, 0.25, 0.65, 0.35, 0.50, 0.80, 0.88),
            // 刘珂明（二刀流）：月光剑按最大生命百分比穿甲、剑舞两连普攻，稳定高额物理输出
            10 => (0.85, 0.90, 0.45, 0.25, 0.65, 0.20, 0.10, 0.30, 0.94),
            // 苏璟静（公主殿下）：公主号令挡伤、光炽剑+裂缝+普攻连招、闪现+/闪现克普攻物理
            11 => (0.35, 0.30, 0.85, 0.35, 0.60, 0.35, 0.45, 0.50, 0.88),
            // 维多利娜（大歌姬）：纯普攻英雄，圣歌加攻加甲后一直普攻；神谕一般不用
            12 => (0.95, 0.95, 0.45, 0.20, 0.45, 0.25, 0.10, 0.50, 0.80),
            _ => (0.50, 0.50, 0.30, 0.30, 0.30, 0.30, 0.30, 0.30, 0.60),
        };

        return new HeroDraftProfile
        {
            HeroId = heroId,
            Name = h.Name,
            Basic = basic,
            Skill = 1.0 - basic,
            Physical = physical,
            Magical = 1.0 - physical,
            AntiBasic = antiBasic,
            AntiSkill = antiSkill,
            AntiPhysical = antiPhysical,
            AntiMagical = antiMagical,
            Control = control,
            Sustain = sustain,
            Power = power,
            DefNorm = Clamp01(h.Def / 10.0),
            AdfNorm = Clamp01(h.Adf / 10.0),
        };
    }

    /// <summary>英雄与体系的契合度（0..1）。</summary>
    public static double Fit(HeroDraftProfile p, AiDraftPlan plan)
    {
        double style = plan.Style == DraftStyle.BasicAttack ? p.Basic : p.Skill;
        double damage = plan.Damage == DraftDamageType.Physical ? p.Physical : p.Magical;
        return Clamp01(0.6 * style + 0.4 * damage);
    }

    // ==================== 策略选择与动态调整 ====================

    /// <summary>评估四种体系的得分（已排序，最高在前），供选择/切换/测试使用。</summary>
    public static IReadOnlyList<(AiDraftPlan Plan, double Score)> EvaluatePlans(
        GameDataCatalog catalog,
        IReadOnlyCollection<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks)
    {
        var scored = AiDraftPlan.All
            .Select(plan => (plan, PlanScore(catalog, plan, available, ownPicks, enemyPicks)))
            .OrderByDescending(x => x.Item2)
            .ToList();
        return scored;
    }

    /// <summary>开局选择本局体系：按候选池契合度 + 对敌方已选的抗性/克制，带少量随机偏好避免每局千篇一律。</summary>
    public static AiDraftPlan ChoosePlan(
        GameDataCatalog catalog,
        IReadOnlyCollection<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks,
        Random? rng = null)
    {
        double bestScore = double.NegativeInfinity;
        AiDraftPlan best = AiDraftPlan.All[0];
        foreach (var plan in AiDraftPlan.All)
        {
            double score = PlanScore(catalog, plan, available, ownPicks, enemyPicks);
            if (rng is not null)
                score += (rng.NextDouble() - 0.5) * 18.0; // 随机幅度：让四种体系在合理范围内轮换（同池也有不同打法）
            if (score > bestScore)
            {
                bestScore = score;
                best = plan;
            }
        }
        return best;
    }

    /// <summary>动态策略：若当前体系仍可用则保持；核心被抢/被 Ban 或敌方阵容明显克制时切换更优体系。</summary>
    public static AiDraftPlan AdaptPlan(
        GameDataCatalog catalog,
        AiDraftPlan current,
        IReadOnlyCollection<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks)
    {
        var ranked = EvaluatePlans(catalog, available, ownPicks, enemyPicks);
        var best = ranked.Count > 0 ? ranked[0].Plan : current;
        if (best == current) return current;
        double currentScore = PlanScore(catalog, current, available, ownPicks, enemyPicks);
        double bestScore = PlanScore(catalog, best, available, ownPicks, enemyPicks);
        // 需要明显优势才换体系，避免禁选来回摇摆
        return bestScore > currentScore + 5.0 ? best : current;
    }

    private static double PlanScore(
        GameDataCatalog catalog,
        AiDraftPlan plan,
        IReadOnlyCollection<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks)
    {
        var own = ownPicks.Distinct().Select(id => Profile(catalog, id)).ToList();
        var enemy = enemyPicks.Distinct().Select(id => Profile(catalog, id)).ToList();

        // 已选英雄是否服务于同一体系（黏性：已有 2~3 个契合英雄就不轻易转体系）
        double ownedFit = own.Sum(p => Fit(p, plan)) * 38.0;

        // 剩余候选池中最好的 3 个可成形英雄
        double availBonus = available.Distinct()
            .Select(id =>
            {
                var p = Profile(catalog, id);
                return Fit(p, plan) * 100.0 + p.Power * 10.0 + ExploitPickBonus(p, plan, enemy) + RoleNeedBonus(p, own);
            })
            .OrderByDescending(v => v)
            .Take(3)
            .Sum() * 0.20;

        // 敌方已选英雄克制该体系的惩罚（按攻略画像：物理免疫/物免/强控对对应体系的压制更重）
        double counterPenalty = enemy.Sum(ep => CounterToPlan(ep, plan)) * 40.0;

        // 敌方平均护甲/魔抗对伤害类型的抑制
        double resistPenalty = 0.0;
        if (enemy.Count > 0)
        {
            double avgDef = enemy.Average(ep => ep.DefNorm);
            double avgAdf = enemy.Average(ep => ep.AdfNorm);
            resistPenalty = (plan.Damage == DraftDamageType.Physical ? avgDef : avgAdf) * 9.0;
        }

        return ownedFit + availBonus - counterPenalty - resistPenalty;
    }

    // ==================== 禁用（BAN）：按策略挑威胁 ====================

    /// <summary>策略禁用：优先处理克制本体系又不在自己计划内的英雄；避开自己体系的高契合英雄。</summary>
    public static int ChooseBan(
        GameDataCatalog catalog,
        AiDraftPlan plan,
        IReadOnlyList<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks,
        Random? rng = null)
    {
        if (available.Count == 0) return 0;
        var enemy = enemyPicks.Distinct().Select(id => Profile(catalog, id)).ToList();

        var scored = available.Distinct()
            .Select(id => (Id: id, Score: BanScore(Profile(catalog, id), plan, enemy)))
            .OrderByDescending(x => x.Score)
            .ToList();

        // 无随机源（测试/确定性调用）直接取最高威胁
        if (rng is null || scored.Count == 1) return scored[0].Id;

        // 在同一策略下从威胁最高的一批里按名次加权随机：既针对体系又不会每局都禁同一个人
        var pool = scored.Take(Math.Min(3, scored.Count)).ToList();
        double totalWeight = 0;
        for (int i = 0; i < pool.Count; i++) totalWeight += pool.Count - i; // 3,2,1 ...
        double roll = rng.NextDouble() * totalWeight;
        for (int i = 0; i < pool.Count; i++)
        {
            roll -= pool.Count - i;
            if (roll <= 0) return pool[i].Id;
        }
        return pool[0].Id;
    }

    /// <summary>单个英雄对本体系的禁用威胁分（越高越该 Ban；己方高契合英雄会被大幅扣分保留）。</summary>
    public static double BanScore(HeroDraftProfile p, AiDraftPlan plan, IReadOnlyList<HeroDraftProfile> enemyPicks)
    {
        double ownFit = Fit(p, plan);
        double styleCounter = plan.Style == DraftStyle.BasicAttack ? p.AntiBasic : p.AntiSkill;
        double damageCounter = plan.Damage == DraftDamageType.Physical ? p.AntiPhysical : p.AntiMagical;

        double threat = 70.0 * styleCounter
                        + 44.0 * damageCounter
                        + 24.0 * p.Control
                        + 14.0 * p.Sustain
                        + 8.0 * p.Power;

        // 与敌方已选英雄同体系的英雄，若被敌方拿到可能增强其阵容（次要）
        if (enemyPicks.Count > 0)
        {
            double synergy = enemyPicks.Max(ep => 1.0 - Math.Abs(ep.Basic - p.Basic) * 0.5);
            threat += 3.0 * synergy;
        }

        // 自己体系想要的高契合英雄不 Ban（保留给自方选用）
        return threat - 150.0 * ownFit;
    }

    // ==================== 选用（PICK）：体系契合 + 面板 + 针对 ====================

    /// <summary>策略选用：体系契合度为主，兼顾面板强度、对敌方已选阵容的克制与队伍功能互补。</summary>
    public static int ChoosePick(
        GameDataCatalog catalog,
        AiDraftPlan plan,
        IReadOnlyList<int> available,
        IReadOnlyList<int> ownPicks,
        IReadOnlyList<int> enemyPicks,
        Random? rng = null)
    {
        if (available.Count == 0) return 0;
        var own = ownPicks.Distinct().Select(id => Profile(catalog, id)).ToList();
        var enemy = enemyPicks.Distinct().Select(id => Profile(catalog, id)).ToList();

        double bestScore = double.NegativeInfinity;
        int bestId = available[0];
        foreach (int id in available.Distinct())
        {
            var p = Profile(catalog, id);
            double score = PickScore(p, plan, own, enemy);
            if (rng is not null)
                score += (rng.NextDouble() - 0.5) * 1.5; // 只做同分微扰，不破坏策略
            if (score > bestScore)
            {
                bestScore = score;
                bestId = id;
            }
        }
        return bestId;
    }

    public static double PickScore(HeroDraftProfile p, AiDraftPlan plan, IReadOnlyList<HeroDraftProfile> ownPicks, IReadOnlyList<HeroDraftProfile> enemyPicks)
    {
        double fit = Fit(p, plan);
        double score = 100.0 * fit + 14.0 * p.Power;
        score += ExploitPickBonus(p, plan, enemyPicks);
        score += RoleNeedBonus(p, ownPicks);
        // 与己方已有英雄的体系一致性（避免转到一半混搭）
        if (ownPicks.Count > 0)
            score += ownPicks.Average(op => Fit(op, plan)) * 10.0;
        return score;
    }

    /// <summary>针对敌方已选阵容的加成：敌方偏普攻/物理时，己方反制与抗性英雄更值钱；反之亦然。</summary>
    private static double ExploitPickBonus(HeroDraftProfile p, AiDraftPlan plan, IReadOnlyList<HeroDraftProfile> enemy)
    {
        if (enemy.Count == 0) return 0.0;
        double eBasic = enemy.Average(e => e.Basic);
        double eSkill = 1.0 - eBasic;
        double ePhys = enemy.Average(e => e.Physical);
        double eMag = 1.0 - ePhys;

        double v = 10.0 * p.AntiBasic * eBasic
                   + 10.0 * p.AntiSkill * eSkill
                   + 8.0 * p.AntiPhysical * ePhys
                   + 8.0 * p.AntiMagical * eMag
                   + 4.0 * p.Control;

        // 敌方双抗/护甲高时，对应穿透/混合伤害英雄更有价值（以己方策略伤害类型判断）
        if (plan.Damage == DraftDamageType.Physical)
            v += (1.0 - enemy.Average(e => e.DefNorm)) * 4.0;
        else
            v += (1.0 - enemy.Average(e => e.AdfNorm)) * 4.0;
        return v;
    }

    /// <summary>队伍功能互补：缺少控制/续航/前排时补对应英雄。</summary>
    private static double RoleNeedBonus(HeroDraftProfile p, IReadOnlyList<HeroDraftProfile> own)
    {
        if (own.Count == 0) return 0.0;
        double ownControl = own.Average(o => o.Control);
        double ownSustain = own.Average(o => o.Sustain);
        double ownDef = own.Average(o => o.DefNorm);
        double v = 0.0;
        if (ownControl < 0.25 && p.Control > 0.35) v += 7.0;
        if (ownSustain < 0.25 && p.Sustain > 0.35) v += 5.0;
        if (ownDef < 0.25 && p.DefNorm > 0.3) v += 4.0;
        return v;
    }

    private static double CounterToPlan(HeroDraftProfile enemy, AiDraftPlan plan)
    {
        double styleCounter = plan.Style == DraftStyle.BasicAttack ? enemy.AntiBasic : enemy.AntiSkill;
        double damageCounter = plan.Damage == DraftDamageType.Physical ? enemy.AntiPhysical : enemy.AntiMagical;
        // 控制同时限制两套体系，权重放低；主要看对普攻/技能的硬克制与对物理/魔法的抗性
        double control = enemy.Control * (plan.Style == DraftStyle.Skill ? 0.6 : 0.45);
        return Clamp01(0.55 * styleCounter + 0.4 * damageCounter + 0.25 * control + 0.10 * enemy.Sustain);
    }

    // ==================== 工具 ====================

    private static double Clamp01(double v, double min = 0.0, double max = 1.0) =>
        Math.Clamp(v, min, max);
}
