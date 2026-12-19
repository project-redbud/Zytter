using Zytter.Core.Battle;
using Zytter.Core.Data;
using Zytter.Core.Rules;

namespace Zytter.Core.Tests;

/// <summary>
/// 属性面板即时同步：装备、结晶之力、Buff/状态施加后必须立刻广播 HeroStatsSyncEvent，
/// 不能等到回合结束才刷新客户端数值。
/// </summary>
public class ImmediateSyncTests
{
    [Fact]
    public void EquipEmitsImmediateHeroStatsSync()
    {
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 4 }, rosterB: new[] { 1 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        double beforeAtk = StatsResolver.Attack(session, a);
        session.PlayerA.Box.Add(15); // 长剑-朝醉青烟：攻击 +5

        session.Execute(new EquipCommand(BattleSide.A, EquipmentSlot.Z, 15));

        var equip = session.Log.OfType<EquipmentChangedEvent>().Last(e => e.Side == BattleSide.A && e.ItemId == 15);
        var sync = session.Log.OfType<HeroStatsSyncEvent>()
            .Where(e => e.Side == BattleSide.A && e.Seq > equip.Seq)
            .OrderBy(e => e.Seq)
            .FirstOrDefault();

        Assert.NotNull(sync);
        Assert.Equal(beforeAtk + 5, sync!.Attack);
        Assert.Equal(StatsResolver.Attack(session, a), sync.Attack);
    }

    [Fact]
    public void UnequipEmitsImmediateHeroStatsSync()
    {
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 4 }, rosterB: new[] { 1 });
        BattleTestHelper.EnterActionPhase(session, 1);
        session.PlayerA.Box.Add(20); // 维多利娜长袍：护甲 +3
        session.Execute(new EquipCommand(BattleSide.A, EquipmentSlot.Z, 20));
        var a = session.PlayerA.Current!;
        double withRobe = StatsResolver.Defense(session, a);

        session.Execute(new EquipCommand(BattleSide.A, EquipmentSlot.Z, 0));

        var removed = session.Log.OfType<EquipmentChangedEvent>().Last(e => e.Side == BattleSide.A && e.ItemId is null);
        var sync = session.Log.OfType<HeroStatsSyncEvent>()
            .Where(e => e.Side == BattleSide.A && e.Seq > removed.Seq)
            .OrderBy(e => e.Seq)
            .FirstOrDefault();

        Assert.NotNull(sync);
        Assert.Equal(withRobe - 3, sync!.Defense);
    }

    [Fact]
    public void CrystalChoiceEmitsImmediateHeroStatsSync()
    {
        var session = BattleTestHelper.CreateSession(seed: 9, rosterA: new[] { 11 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        double beforeAtk = StatsResolver.Attack(session, a);

        session.Execute(new CrystalChoiceCommand(BattleSide.A, 2)); // 苏璟静分支2：基础攻击 +4

        var chosen = session.Log.OfType<CrystalChosenEvent>().Single(e => e.Side == BattleSide.A);
        var sync = session.Log.OfType<HeroStatsSyncEvent>()
            .Where(e => e.Side == BattleSide.A && e.Seq > chosen.Seq)
            .OrderBy(e => e.Seq)
            .FirstOrDefault();

        Assert.NotNull(sync);
        Assert.Equal(beforeAtk + 4, sync!.Attack);
        Assert.Equal(StatsResolver.Attack(session, a), sync.Attack);
    }

    [Fact]
    public void FirstRoundStartEmitsStatsSyncBeforeActions()
    {
        var session = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var started = session.Log.OfType<RoundStartedEvent>().First(e => e.Round == 1);
        var sync = session.Log.OfType<HeroStatsSyncEvent>()
            .Where(e => e.Seq > started.Seq)
            .OrderBy(e => e.Seq)
            .FirstOrDefault(e => e.Side == BattleSide.A);

        Assert.NotNull(sync);
        Assert.Equal(session.PlayerA.Current!.Stats.Hp, sync!.Hp);
    }

    [Fact]
    public void BuffAppliedDuringActionEmitsImmediateStatsSyncBeforeRoundEnd()
    {
        // 刘晓释解放真名（W）：每层 +2 攻击、+1 护甲；行动结算后、回合结束前就应广播同步
        var session = BattleTestHelper.CreateSession(seed: 3, rosterA: new[] { 2 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        double beforeAtk = StatsResolver.Attack(session, session.PlayerA.Current!);

        session.Execute(new SubmitActionCommand(BattleSide.A, new CastSkillAction(SkillSlot.W)));
        session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(session, 5.01);

        var events = session.Log.ToList();
        int buffIdx = events.FindIndex(e => e is BuffAppliedEvent { BuffId: "liberation" });
        int roundEndIdx = events.FindIndex(e => e is RoundEndedEvent);
        Assert.True(buffIdx >= 0, "应产生解放真名 BuffAppliedEvent");
        Assert.True(roundEndIdx > buffIdx, "回合结束事件应在 Buff 之后");

        var sync = events.Skip(buffIdx + 1).Take(roundEndIdx - buffIdx - 1)
            .OfType<HeroStatsSyncEvent>()
            .FirstOrDefault(e => e.Side == BattleSide.A);
        Assert.NotNull(sync);
        Assert.Equal(beforeAtk + 2, sync!.Attack);
    }
}
