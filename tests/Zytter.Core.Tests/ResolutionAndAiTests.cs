using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Data;

namespace Zytter.Core.Tests;

/// <summary>行动分拍结算（后手延迟/阵亡延迟换人）与 AI 购物、装备、随机禁用行为测试。</summary>
public class ResolutionAndAiTests
{
    [Fact]
    public void SecondActionResolvesAfterDelay()
    {
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1 }, rosterB: new[] { 1 });
        BattleTestHelper.EnterActionPhase(session, 1);

        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new BasicAttackAction()));

        // A 方先手：第一位行动立即结算，第二位延迟 SecondActionDelaySeconds(1.2s)
        Assert.Single(session.Log.OfType<BasicAttackEvent>());
        Assert.Equal(BattleSide.A, session.Log.OfType<BasicAttackEvent>().First().Side);

        BattleTestHelper.Tick(session, 1.0);
        Assert.Single(session.Log.OfType<BasicAttackEvent>());

        BattleTestHelper.Tick(session, 0.25);
        var attacks = session.Log.OfType<BasicAttackEvent>().ToList();
        Assert.Equal(2, attacks.Count);
        Assert.Equal(BattleSide.B, attacks[1].Side);
    }

    [Fact]
    public void ActionInvalidatedBeforeDelayedResolutionIsSkippedNotThrown()
    {
        // 罗天杰第 2 回合 HP10 提交断骨剑（合法），但奕阳先手普攻把他打到 5 血 → 结算时不足 7 血
        var session = BattleTestHelper.CreateSession(seed: 41, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 2);
        session.PlayerA.Current!.Stats.AddActionPower(10); // 确保 A 先手
        var luo = session.PlayerB.Current!;
        luo.Stats.AddHp(-(luo.Stats.Hp - 10));
        luo.Stats.AddMp(10);

        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new CastSkillAction(SkillSlot.E))); // 提交时 HP10 > 7 合法
        BattleTestHelper.Tick(session, 5.01);

        Assert.Contains(session.Log, e => e is ActionSkippedEvent { Side: BattleSide.B, Reason: "bone_breaker_hp" });
        Assert.True(session.PlayerB.Current!.Stats.Hp <= 7); // 仅受先手普攻，断骨剑被跳过未再自损
    }

    [Fact]
    public void DeathAnnouncedImmediatelyButReviveDelayedTwoSeconds()
    {
        var session = BattleTestHelper.CreateSession(seed: 2, rosterA: new[] { 1 }, rosterB: new[] { 1, 2 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var victim = session.PlayerB.Current!;
        victim.Stats.AddHp(-(victim.Stats.Hp - 1)); // 1 点生命，被普攻击杀

        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));

        // 阵亡立即宣告，但换人（复活）要等 2 秒
        Assert.Contains(session.Log, e => e is HeroDiedEvent { Side: BattleSide.B });
        Assert.DoesNotContain(session.Log, e => e is HeroSwitchedEvent);

        BattleTestHelper.Tick(session, 1.75); // 1.75s < 2s
        Assert.DoesNotContain(session.Log, e => e is HeroSwitchedEvent);

        BattleTestHelper.Tick(session, 0.5); // 累计 2.25s ≥ 2s
        Assert.Contains(session.Log, e => e is HeroSwitchedEvent { Side: BattleSide.B });
        Assert.Equal(1, session.PlayerB.RosterIndex);
    }

    [Fact]
    public void AiBuysPriorityEquipmentAndEquipsItInActionPhase()
    {
        // 奕阳（MP18 / 回蓝3）：红月神杖后按攻略首选学生会的会徽（+3 行动力，配 E 凑 9 保证暗影之刺命中）
        var session = BattleTestHelper.CreateSession(seed: 3, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, session.Phase);

        session.PlayerA.Wallet.Add(50);
        var driver = new AiDriver();
        var roomId = Guid.NewGuid();
        driver.TickBattle(session, BattleSide.A, roomId);

        // 红月神杖买两次升级为二阶红月神杖，再买学生会的会徽；两件装备槽已满即停
        Assert.Contains(27, session.PlayerA.Box.Items); // 二阶红月神杖
        Assert.Contains(25, session.PlayerA.Box.Items); // 学生会的会徽（行动力 +3）
        Assert.Equal(2, session.PlayerA.Box.Count);
        Assert.Equal(39, session.PlayerA.Wallet.Gold); // 57 - 红月6 - 升级6 - 会徽6

        // 关闭商店 → 进入行动阶段，AI 自动把盒中两件装备穿上 Z/X 槽
        BattleTestHelper.Tick(session, 20.01);
        while (session.Phase != BattlePhase.Action)
            BattleTestHelper.Tick(session, 0.25);
        driver.TickBattle(session, BattleSide.A, roomId);
        driver.TickBattle(session, BattleSide.A, roomId);

        var worn = session.PlayerA.Current!.Equipment;
        var ids = new[] { worn.GetWorn(EquipmentSlot.Z), worn.GetWorn(EquipmentSlot.X) };
        Assert.Contains(27, ids);
        Assert.Contains(25, ids);
    }

    [Fact]
    public void AiOnlyBuysImmediateSmallPotionUpToThreeTimes()
    {
        var session = BattleTestHelper.CreateSession(seed: 4, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, session.Phase);

        var me = session.PlayerA.Current!;
        me.Stats.AddHp(-(me.Stats.Hp - 1)); // 1 点生命
        session.PlayerA.Wallet.Add(2);

        var driver = new AiDriver();
        driver.TickBattle(session, BattleSide.A, Guid.NewGuid());

        // 只买即买即回的回复药(id 2)，最多 3 次；不买中/大回复药，不放入道具盒
        Assert.Equal(3, session.PlayerA.SmallPotionPurchased);
        Assert.Equal(7, me.Stats.Hp);
        Assert.DoesNotContain(2, session.PlayerA.Box.Items);
        Assert.DoesNotContain(3, session.PlayerA.Box.Items);
        Assert.DoesNotContain(4, session.PlayerA.Box.Items);

        // 买满 3 次后即使残血、金币充足也不会再选择回血
        me.Stats.AddHp(-(me.Stats.Hp - 1));
        session.PlayerA.Wallet.Add(50);
        Assert.NotEqual(AiBrain.SmallPotionId, AiBrain.ChooseShopPurchase(session, BattleSide.A));
    }

    [Fact]
    public void AiBuysCounterItemsAccordingToEnemyRoster()
    {
        // 敌方有张可汐(id 8) → 夜宴之声（用罗天杰验证通用针对装；奕阳会优先学生会会徽，见上一条测试）
        var s1 = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 4 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(s1, 5);
        BattleTestHelper.PlayRound(s1, new SkipAction(), new SkipAction());
        s1.PlayerA.Wallet.Add(60);
        DrainShop(s1);

        Assert.Contains(14, s1.Log.OfType<ItemObtainedEvent>().Select(e => e.ItemId)); // 先买红月
        Assert.Contains(26, s1.PlayerA.Box.Items);                                      // 夜宴之声

        // 敌方有郑心予(id 9) → 破军之矛
        var s2 = BattleTestHelper.CreateSession(seed: 6, rosterA: new[] { 4 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(s2, 5);
        BattleTestHelper.PlayRound(s2, new SkipAction(), new SkipAction());
        s2.PlayerA.Wallet.Add(60);
        DrainShop(s2);

        Assert.Contains(19, s2.PlayerA.Box.Items); // 破军之矛
    }

    [Fact]
    public void LiuXiaoShiSoftEnemyBuysDefensiveGearForSnipeRoute()
    {
        // 敌方张可汐（软输出）→ 刘晓释走秒杀路线，买防御装+守护之戒，不买红月/青烟
        var session = BattleTestHelper.CreateSession(seed: 61, rosterA: new[] { 2 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, session.Phase);
        session.PlayerA.Wallet.Add(15);

        DrainShop(session);

        Assert.Contains(23, session.PlayerA.Box.Items); // 守护之戒（+4 生命回复）
        Assert.True(session.PlayerA.Box.Contains(21) || session.PlayerA.Box.Contains(22)); // 圣月斗篷/坚韧者之盾
        Assert.DoesNotContain(14, session.PlayerA.Box.Items);
        Assert.DoesNotContain(15, session.PlayerA.Box.Items);
        Assert.Equal(2, session.PlayerA.Box.Count);
    }

    [Fact]
    public void AiBasicAttackEquipmentFollowsStrengthOrderNotHeroLineup()
    {
        // 普攻系英雄（罗天杰4 / 刘珂明10 / 刘晓释2）统一按 青烟 > 猎杀者 > 鹰角弓 的强度顺序，不再按英雄/阵容区分
        foreach (int heroId in new[] { 4, 10, 2 })
        {
            var session = BattleTestHelper.CreateSession(seed: (ulong)(10 + heroId), rosterA: new[] { heroId }, rosterB: new[] { 5 });
            var order = AiBrain.DesiredEquipmentOrder(session, BattleSide.A);
            int qing = order.ToList().IndexOf(15);  // 长剑-朝醉青烟（最强）
            int hunter = order.ToList().IndexOf(17); // 狩猎者匕首
            int bow = order.ToList().IndexOf(16);    // 鹰角弓（最弱）
            Assert.True(qing >= 0 && hunter >= 0 && bow >= 0, $"hero {heroId} 缺少普攻装备候选");
            Assert.True(qing < hunter && hunter < bow, $"hero {heroId} 普攻装备顺序应为 青烟→猎杀者→鹰角弓");
        }
    }

    [Fact]
    public void AiBuysBestAffordableEquipmentWithLimitedGold()
    {
        static void SetGold(BattlePlayer player, int target)
        {
            int diff = target - player.Wallet.Gold;
            if (diff > 0) player.Wallet.Add(diff);
            else if (diff < 0) player.Wallet.Spend(-diff);
        }

        // 罗天杰（普攻系）：金币 4 买不起红月(6)/青烟(10)/猎杀者(8)，买得起的下一档鹰角弓(4)
        var poor = BattleTestHelper.CreateSession(seed: 30, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(poor, 5);
        BattleTestHelper.PlayRound(poor, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, poor.Phase);
        SetGold(poor.PlayerA, 4); // 回合本身已给 7 金币，这里精确设为 4
        Assert.Equal(4, poor.PlayerA.Wallet.Gold);
        Assert.Equal(16, AiBrain.ChooseShopPurchase(poor, BattleSide.A)); // 鹰角弓

        // 金币 20：先买红月(6)+升级二阶(6)，剩 8 时买得起的最高档是猎杀者(8)，而不是攒钱等青烟，也不是按英雄选
        var rich = BattleTestHelper.CreateSession(seed: 31, rosterA: new[] { 10 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(rich, 5);
        BattleTestHelper.PlayRound(rich, new SkipAction(), new SkipAction());
        SetGold(rich.PlayerA, 20);
        DrainShop(rich);
        Assert.Contains(27, rich.PlayerA.Box.Items); // 二阶红月神杖
        Assert.Contains(17, rich.PlayerA.Box.Items); // 猎杀者（剩 8 金币能买的最强普攻装）

        // 金币 30：买完红月升级后剩 18，直接买最强普攻装青烟(10)，不再选猎杀者/鹰角弓
        var richest = BattleTestHelper.CreateSession(seed: 32, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(richest, 5);
        BattleTestHelper.PlayRound(richest, new SkipAction(), new SkipAction());
        SetGold(richest.PlayerA, 30);
        DrainShop(richest);
        Assert.Contains(27, richest.PlayerA.Box.Items);
        Assert.Contains(15, richest.PlayerA.Box.Items); // 青烟
        Assert.DoesNotContain(17, richest.PlayerA.Box.Items);
        Assert.DoesNotContain(16, richest.PlayerA.Box.Items);
    }

    private static void DrainShop(BattleSession session)
    {
        var driver = new AiDriver();
        driver.TickBattle(session, BattleSide.A, Guid.NewGuid());
    }
}
