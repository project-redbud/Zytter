using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Data;

namespace Zytter.Core.Tests;

/// <summary>交替先手、托管命令与 AI 回合延时购买回归测试。</summary>
public class AutoPlayAndPacingTests
{
    [Fact]
    public void TieBreakAlternatesFirstMoverByRound()
    {
        // 镜像英雄（同优先级、同行动力）：第 1 回合 A 先手，第 2 回合 B 先手，第 3 回合 A 先手
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1 }, rosterB: new[] { 1 });
        BattleTestHelper.EnterActionPhase(session, 1);
        int before = session.Log.Count;
        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new BasicAttackAction()));
        Assert.Equal(BattleSide.A, session.Log.Skip(before).OfType<BasicAttackEvent>().First().Side);
        BattleTestHelper.Tick(session, 5.01);

        BattleTestHelper.EnterActionPhase(session, 2);
        before = session.Log.Count;
        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new BasicAttackAction()));
        Assert.Equal(BattleSide.B, session.Log.Skip(before).OfType<BasicAttackEvent>().First().Side);
        BattleTestHelper.Tick(session, 5.01);

        BattleTestHelper.EnterActionPhase(session, 3);
        before = session.Log.Count;
        session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction()));
        session.Execute(new SubmitActionCommand(BattleSide.B, new BasicAttackAction()));
        Assert.Equal(BattleSide.A, session.Log.Skip(before).OfType<BasicAttackEvent>().First().Side);
    }

    [Fact]
    public void SetAutoPlayCommandsToggleStateAndEmitOnce()
    {
        var session = BattleTestHelper.CreateSession(seed: 4, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        session.Execute(new SetAutoPlayCommand(BattleSide.A, true));
        Assert.True(session.IsAutoPlay(BattleSide.A));
        Assert.False(session.IsAutoPlay(BattleSide.B));
        Assert.Single(session.Log.OfType<AutoPlayChangedEvent>());
        Assert.Contains(session.Log, e => e is AutoPlayChangedEvent { Side: BattleSide.A, Enabled: true });

        // 幂等：重复开启不重复广播
        session.Execute(new SetAutoPlayCommand(BattleSide.A, true));
        Assert.Single(session.Log.OfType<AutoPlayChangedEvent>());

        session.Execute(new SetAutoPlayCommand(BattleSide.A, false));
        Assert.False(session.IsAutoPlay(BattleSide.A));
        Assert.Equal(2, session.Log.OfType<AutoPlayChangedEvent>().Count());
    }

    [Fact]
    public void AutoPlayedPlayerSideIsDrivenByAiDriver()
    {
        var session = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var driver = new AiDriver();
        var roomId = Guid.NewGuid();

        session.Execute(new SetAutoPlayCommand(BattleSide.A, true));
        driver.TickBattle(session, BattleSide.A, roomId);
        Assert.True(session.HasPendingAction(BattleSide.A));
        Assert.Contains(session.Log, e => e is ActionLockedEvent { Side: BattleSide.A });

        // 同一驱动实例在同一房间可分别服务 A/B 双方商店（(房间,方) 状态独立）
        var shop = BattleTestHelper.CreateSession(seed: 6, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(shop, 5);
        BattleTestHelper.PlayRound(shop, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, shop.Phase);
        shop.PlayerA.Wallet.Add(20);
        shop.PlayerB.Wallet.Add(20);
        var shopRoom = Guid.NewGuid();
        driver.TickBattle(shop, BattleSide.A, shopRoom);
        driver.TickBattle(shop, BattleSide.B, shopRoom);
        Assert.True(shop.PlayerA.Box.Count > 0);
        Assert.True(shop.PlayerB.Box.Count > 0);
    }

    [Fact]
    public void AiBuysRoundExtendAtLastShopWhenBehind()
    {
        var session = BattleTestHelper.CreateSession(seed: 8, rosterA: new[] { 3 }, rosterB: new[] { 4 });
        for (int round = 1; round <= 31; round++)
        {
            BattleTestHelper.EnterActionPhase(session, round);
            BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        }
        Assert.Equal(BattlePhase.Shop, session.Phase);
        Assert.Equal(32, session.NextRound);
        Assert.Equal(35, session.RoundLimit);

        // 劣势：当前英雄血量百分比明显落后 → 购买回合延时
        session.PlayerA.Current!.Stats.AddHp(-12);
        int goldBefore = session.PlayerA.Wallet.Gold;
        Assert.Equal(AiBrain.RoundExtendId, AiBrain.ChooseShopPurchase(session, BattleSide.A));
        session.Execute(new ShopPurchaseCommand(BattleSide.A, AiBrain.RoundExtendId));
        Assert.True(session.PlayerA.RoundExtendPurchased);
        Assert.Equal(40, session.RoundLimit);
        Assert.Equal(goldBefore - session.Catalog.GetItem(AiBrain.RoundExtendId).Gold, session.PlayerA.Wallet.Gold);
        Assert.Contains(session.Log, e => e is RoundLimitChangedEvent { RoundLimit: 40 });
    }

    [Fact]
    public void AiDoesNotBuyRoundExtendWhenAhead()
    {
        var session = BattleTestHelper.CreateSession(seed: 9, rosterA: new[] { 3 }, rosterB: new[] { 4 });
        for (int round = 1; round <= 31; round++)
        {
            BattleTestHelper.EnterActionPhase(session, round);
            BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        }
        Assert.Equal(BattlePhase.Shop, session.Phase);
        Assert.NotEqual(AiBrain.RoundExtendId, AiBrain.ChooseShopPurchase(session, BattleSide.A));
    }

    [Fact]
    public void DisconnectEnablesAutoPlayWithoutFinishingAndReconnectRestoresControl()
    {
        var session = BattleTestHelper.CreateSession(seed: 10, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        session.Disconnect(BattleSide.A);
        Assert.False(session.IsFinished);
        Assert.True(session.IsDisconnected(BattleSide.A));
        Assert.True(session.IsAutoPlay(BattleSide.A));
        Assert.Contains(session.Log, e => e is DisconnectedEvent { Side: BattleSide.A });
        Assert.Contains(session.Log, e => e is AutoPlayChangedEvent { Side: BattleSide.A, Enabled: true });
        Assert.DoesNotContain(session.Log, e => e is BattleEndedEvent);

        // 重复掉线幂等
        session.Disconnect(BattleSide.A);
        Assert.Single(session.Log.OfType<DisconnectedEvent>());
        Assert.Single(session.Log.OfType<AutoPlayChangedEvent>());

        // 重连：取消掉线自动托管，交还操作权，比赛仍在进行
        session.Reconnect(BattleSide.A);
        Assert.False(session.IsDisconnected(BattleSide.A));
        Assert.False(session.IsAutoPlay(BattleSide.A));
        Assert.False(session.IsFinished);
        Assert.Contains(session.Log, e => e is AutoPlayChangedEvent { Side: BattleSide.A, Enabled: false });
        // 重连后可正常提交行动
        session.Execute(new SubmitActionCommand(BattleSide.A, new SkipAction()));
        Assert.True(session.HasPendingAction(BattleSide.A));
    }

    [Fact]
    public void ManualAutoPlayIsKeptAfterReconnect()
    {
        var session = BattleTestHelper.CreateSession(seed: 11, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        session.Execute(new SetAutoPlayCommand(BattleSide.A, true));
        session.Disconnect(BattleSide.A);
        // 掉线前玩家已自行开启托管：重连后保持托管
        session.Reconnect(BattleSide.A);
        Assert.True(session.IsAutoPlay(BattleSide.A));
        Assert.False(session.IsDisconnected(BattleSide.A));
        Assert.Single(session.Log.OfType<AutoPlayChangedEvent>());
    }

    [Fact]
    public void DisconnectDuringAiPracticeAlsoContinues()
    {
        var session = BattleTestHelper.CreateSession(seed: 12, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        session.Disconnect(BattleSide.A);
        var driver = new AiDriver();
        var roomId = Guid.NewGuid();
        driver.TickBattle(session, BattleSide.A, roomId);
        Assert.True(session.HasPendingAction(BattleSide.A));
        Assert.False(session.IsFinished);
    }
}
