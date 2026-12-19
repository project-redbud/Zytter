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

/// <summary>英雄在禁选策略里的画像（由英雄属性 + 技能描述关键词推算，数据驱动）。</summary>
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
    public double Power;        // 综合面板（约 0.7~1.2）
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
        var skills = h.SkillIds.Select(catalog.GetSkill).ToList();
        string text = string.Join("\n", skills.Select(s => s.Name + " " + s.Describe));

        int basicHints = CountWords(text, "普通攻击", "普攻", "攻击力");
        int magicHints = CountWords(text, "魔法伤害", "魔法值", "魔法防御", "魔法穿透");
        int physHints = CountWords(text, "物理伤害", "物理穿透", "物理护甲", "攻击力");
        int controlHits = CountWords(text, "行动不能", "行动受限", "战斗不能", "施法不能", "攻击不能", "仅能使用普攻", "必须遵守");
        int sustainHits = CountWords(text, "免疫", "回复", "护盾", "抵挡", "闪避", "复苏", "禁卫军");

        bool physicalImmune = text.Contains("免疫所有物理伤害");
        bool physicalReduce = text.Contains("物理伤害") && (text.Contains("减少") || text.Contains("减免"));
        bool allImmune = text.Contains("免疫所有伤害");
        bool evadeBasic80 = text.Contains("80%闪避普通攻击");
        bool evadeBasic60 = text.Contains("60%闪避普通攻击");
        bool restrictBasicOnly = text.Contains("仅能使用普攻");

        double control = Clamp01(controlHits * 0.42);

        double antiPhysical = Clamp01((physicalImmune ? 0.95 : 0.0)
                                      + (physicalReduce ? 0.75 : 0.0)
                                      + (allImmune ? 0.5 : 0.0)
                                      + h.Def * 0.035);
        double antiMagical = Clamp01((allImmune ? 0.85 : 0.0)
                                     + (text.Contains("魔法防御") ? 0.15 : 0.0)
                                     + h.Adf * 0.045);
        double antiBasic = Clamp01((evadeBasic80 ? 0.85 : evadeBasic60 ? 0.6 : 0.0)
                                   + antiPhysical * 0.65
                                   + h.Def * 0.02);
        double antiSkill = Clamp01((restrictBasicOnly ? 0.9 : 0.0)
                                   + (allImmune ? 0.75 : 0.0)
                                   + control * 0.35);

        double sustain = Clamp01(sustainHits * 0.16 + h.Hp * 0.006);

        // 流派：主普攻 / 主技能（普攻型技能文案加分，魔法/魔法值型技能文案加分）
        double basicRaw = h.Atk * 1.2 + h.Move * 0.35 + basicHints * 3.0 + h.Def * 0.2;
        double skillRaw = h.Mp * 0.5 + h.Remp * 1.5 + magicHints * 3.0 + h.Adf * 0.4;
        double basicShare = Clamp01(basicRaw / (basicRaw + skillRaw), 0.08, 0.92);

        // 伤害类型：物理 / 魔法
        double physRaw = h.Atk * 1.0 + h.Move * 0.25 + physHints * 2.4 + h.Def * 0.15;
        double magRaw = h.Mp * 0.32 + h.Remp * 0.8 + magicHints * 3.0 + h.Adf * 0.5;
        double physShare = Clamp01(physRaw / (physRaw + magRaw), 0.08, 0.92);

        double powerRaw = h.Hp * 2 + h.Atk * 3 + h.Def * 2 + h.Adf * 2 + h.Move * 2 + h.Remp;

        return new HeroDraftProfile
        {
            HeroId = heroId,
            Name = h.Name,
            Basic = basicShare,
            Skill = 1.0 - basicShare,
            Physical = physShare,
            Magical = 1.0 - physShare,
            AntiBasic = antiBasic,
            AntiSkill = antiSkill,
            AntiPhysical = antiPhysical,
            AntiMagical = antiMagical,
            Control = control,
            Sustain = sustain,
            Power = powerRaw / 100.0,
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
        return bestScore > currentScore * 1.12 + 3.0 ? best : current;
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

        // 敌方已选英雄克制该体系的惩罚
        double counterPenalty = enemy.Sum(ep => CounterToPlan(ep, plan)) * 24.0;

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
        double control = enemy.Control * (plan.Style == DraftStyle.Skill ? 0.6 : 0.45);
        return Clamp01(0.55 * styleCounter + 0.4 * damageCounter + 0.35 * control + 0.12 * enemy.Sustain);
    }

    // ==================== 工具 ====================

    private static int CountWords(string text, params string[] words) => words.Sum(w => CountOccurrences(text, w));

    private static int CountOccurrences(string text, string word)
    {
        if (string.IsNullOrEmpty(word)) return 0;
        int count = 0, index = 0;
        while ((index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += word.Length;
        }
        return count;
    }

    private static double Clamp01(double v, double min = 0.0, double max = 1.0) =>
        Math.Clamp(v, min, max);
}
