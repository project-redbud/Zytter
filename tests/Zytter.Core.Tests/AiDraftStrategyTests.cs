using Zytter.Core.Ai;
using Zytter.Core.Data;
using Zytter.Core.Drafting;

namespace Zytter.Core.Tests;

/// <summary>AI 禁选体系策略（主普攻/主技能 × 主物理/主魔法 + 动态 BP）测试。</summary>
public class AiDraftStrategyTests
{
    private static GameDataCatalog Catalog => BattleTestHelper.Catalog;
    private static int[] AllIds => Enumerable.Range(1, 12).ToArray();

    [Fact]
    public void PlanSelectionFollowsPoolComposition()
    {
        // 物理普攻池：刘晓释/罗天杰/刘珂明/维多利娜/杨圣诺 → 应选主普攻·物理
        var physRank = AiDraftStrategy.EvaluatePlans(Catalog, new[] { 2, 4, 10, 12, 3 }, Array.Empty<int>(), Array.Empty<int>());
        Assert.Equal(DraftStyle.BasicAttack, physRank[0].Plan.Style);
        Assert.Equal(DraftDamageType.Physical, physRank[0].Plan.Damage);

        // 法术技能池：奕阳/张枫/郈与却/谢悠涵/张可汐/郑心予 → 应选主技能·魔法
        var magicRank = AiDraftStrategy.EvaluatePlans(Catalog, new[] { 1, 5, 6, 7, 8, 9 }, Array.Empty<int>(), Array.Empty<int>());
        Assert.Equal(DraftStyle.Skill, magicRank[0].Plan.Style);
        Assert.Equal(DraftDamageType.Magical, magicRank[0].Plan.Damage);
    }

    [Fact]
    public void PlanAndBanVaryAcrossDraftsNotFixed()
    {
        var rng = new Random(7);
        var bans = new HashSet<int>();
        var plans = new HashSet<AiDraftPlan>();
        for (int i = 0; i < 60; i++)
        {
            var plan = AiDraftStrategy.ChoosePlan(Catalog, AllIds, Array.Empty<int>(), Array.Empty<int>(), rng);
            plans.Add(plan);
            bans.Add(AiDraftStrategy.ChooseBan(Catalog, plan, AllIds, Array.Empty<int>(), Array.Empty<int>(), rng));
        }
        Assert.True(plans.Count >= 2, "多局应出现不同体系");
        Assert.True(bans.Count >= 3, "AI 禁用不应固定为同一英雄");
    }

    [Fact]
    public void BanTargetsCounterToPlanAndSparesOwnBasicHeroes()
    {
        var plan = new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Physical);
        int ban = AiDraftStrategy.ChooseBan(Catalog, plan, AllIds, Array.Empty<int>(), Array.Empty<int>(), rng: null);

        // 确定性调用取威胁最高者：张可汐（免疫物理+强控）或郑心予/谢悠涵等克制普攻物理的英雄
        Assert.Contains(ban, new[] { 8, 9, 7 });

        var zkx = AiDraftStrategy.BanScore(AiDraftStrategy.Profile(Catalog, 8), plan, Array.Empty<HeroDraftProfile>());
        var ltj = AiDraftStrategy.BanScore(AiDraftStrategy.Profile(Catalog, 4), plan, Array.Empty<HeroDraftProfile>());
        Assert.True(zkx > ltj + 20, "克制体系的张可汐威胁分应明显高于己方普攻核心罗天杰（后者应保留）");

        // 确定性调用必须等于所有候选中的最高分
        var maxId = AllIds.OrderByDescending(id => AiDraftStrategy.BanScore(AiDraftStrategy.Profile(Catalog, id), plan, Array.Empty<HeroDraftProfile>())).First();
        Assert.Equal(maxId, ban);
    }

    [Fact]
    public void PickFollowsStrategyFitRatherThanRawPower()
    {
        // 面板战力最高是杨圣诺(111)，但主技能·魔法体系应优先选高契合法师
        var skillMagic = new AiDraftPlan(DraftStyle.Skill, DraftDamageType.Magical);
        int pick = AiDraftStrategy.ChoosePick(Catalog, skillMagic, AllIds, Array.Empty<int>(), Array.Empty<int>(), rng: null);
        Assert.NotEqual(3, pick); // 不是纯粹按面板最高
        Assert.True(AiDraftStrategy.Fit(AiDraftStrategy.Profile(Catalog, pick), skillMagic) >= 0.70,
            $"选出的英雄 {pick} 应契合主技能·魔法体系");
        Assert.Contains(pick, new[] { 1, 6, 9, 8, 7 });

        // 主普攻·物理体系应选普攻物理核心（罗天杰/刘珂明/维多利娜）
        var basicPhys = new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Physical);
        int pickPhys = AiDraftStrategy.ChoosePick(Catalog, basicPhys, AllIds, Array.Empty<int>(), Array.Empty<int>(), rng: null);
        Assert.Contains(pickPhys, new[] { 4, 10, 12 });
    }

    [Fact]
    public void PlanAdaptsWhenCorePoolRemovedOrEnemyCounters()
    {
        var skillMagic = new AiDraftPlan(DraftStyle.Skill, DraftDamageType.Magical);

        // 法师池被 Ban 光，只剩物理普攻池 → 动态切到主普攻·物理
        var adapted1 = AiDraftStrategy.AdaptPlan(Catalog, skillMagic, new[] { 2, 4, 10, 12 }, Array.Empty<int>(), Array.Empty<int>());
        Assert.Equal(new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Physical), adapted1);

        // 开局主普攻·物理，但敌方拿到张可汐+郑心予（物理免疫/物免80%+仅能普攻） → 动态转主技能·魔法
        var basicPhys = new AiDraftPlan(DraftStyle.BasicAttack, DraftDamageType.Physical);
        var adapted2 = AiDraftStrategy.AdaptPlan(Catalog, basicPhys, AllIds, Array.Empty<int>(), new[] { 8, 9 });
        Assert.Equal(skillMagic, adapted2);
    }

    [Fact]
    public void AiDriverCompletesStrategicDraft()
    {
        var draft = new DraftSession(Guid.NewGuid(), AllIds.ToList());
        var driver = new AiDriver();
        draft.Start();
        draft.Tick(DraftSession.ReadySeconds + 0.1);

        for (int guard = 0; guard < 40 && !draft.IsCompleted; guard++)
        {
            switch (draft.Phase)
            {
                case DraftPhase.Acting:
                    driver.TickDraft(draft, draft.CurrentActingSide);
                    break;
                case DraftPhase.Transition:
                    draft.Tick(DraftSession.TransitionSeconds + 0.1);
                    break;
                case DraftPhase.Ordering:
                    driver.TickDraft(draft, "A");
                    driver.TickDraft(draft, "B");
                    if (!draft.IsCompleted) draft.Tick(DraftSession.OrderSeconds + 0.1);
                    break;
                default:
                    draft.Tick(0.5);
                    break;
            }
        }

        Assert.True(draft.IsCompleted, "AI 双方应能完成整套禁选");
        Assert.NotNull(draft.Result);
        Assert.Equal(3, draft.PicksA.Count);
        Assert.Equal(3, draft.PicksB.Count);
        Assert.NotNull(driver.GetDraftPlan(draft));
    }
}
