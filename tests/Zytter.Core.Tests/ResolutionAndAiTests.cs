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
        // 奕阳（MP18 / 回蓝3）：法师 → 红月神杖优先，其次紫月神杖
        var session = BattleTestHelper.CreateSession(seed: 3, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, session.Phase);

        session.PlayerA.Wallet.Add(50);
        var driver = new AiDriver();
        var roomId = Guid.NewGuid();
        driver.TickBattle(session, BattleSide.A, roomId);

        // 红月神杖买两次升级为二阶红月神杖，再买紫月神杖；两件装备槽已满即停
        Assert.Contains(27, session.PlayerA.Box.Items); // 二阶红月神杖
        Assert.Contains(13, session.PlayerA.Box.Items); // 紫月神杖
        Assert.Equal(2, session.PlayerA.Box.Count);
        Assert.Equal(36, session.PlayerA.Wallet.Gold); // 57 - 红月6 - 升级6 - 紫月9

        // 关闭商店 → 进入行动阶段，AI 自动把盒中两件装备穿上 Z/X 槽
        BattleTestHelper.Tick(session, 20.01);
        while (session.Phase != BattlePhase.Action)
            BattleTestHelper.Tick(session, 0.25);
        driver.TickBattle(session, BattleSide.A, roomId);
        driver.TickBattle(session, BattleSide.A, roomId);

        var worn = session.PlayerA.Current!.Equipment;
        var ids = new[] { worn.GetWorn(EquipmentSlot.Z), worn.GetWorn(EquipmentSlot.X) };
        Assert.Contains(27, ids);
        Assert.Contains(13, ids);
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
        // 敌方有张可汐(id 8) → 夜宴之声
        var s1 = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 1 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(s1, 5);
        BattleTestHelper.PlayRound(s1, new SkipAction(), new SkipAction());
        s1.PlayerA.Wallet.Add(60);
        DrainShop(s1);

        Assert.Contains(14, s1.Log.OfType<ItemObtainedEvent>().Select(e => e.ItemId)); // 先买红月
        Assert.Contains(26, s1.PlayerA.Box.Items);                                      // 夜宴之声

        // 敌方有郑心予(id 9) → 破军之矛
        var s2 = BattleTestHelper.CreateSession(seed: 6, rosterA: new[] { 1 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(s2, 5);
        BattleTestHelper.PlayRound(s2, new SkipAction(), new SkipAction());
        s2.PlayerA.Wallet.Add(60);
        DrainShop(s2);

        Assert.Contains(19, s2.PlayerA.Box.Items); // 破军之矛
    }

    [Fact]
    public void AiBanIsRandomNotFixed()
    {
        var available = Enumerable.Range(1, 12).ToList();
        var picks = Enumerable.Range(0, 80)
            .Select(_ => AiBrain.ChooseBan(BattleTestHelper.Catalog, available))
            .ToList();
        Assert.True(picks.Distinct().Count() > 3, "AI 禁用应当随机而非固定");
    }

    private static void DrainShop(BattleSession session)
    {
        var driver = new AiDriver();
        driver.TickBattle(session, BattleSide.A, Guid.NewGuid());
    }
}
