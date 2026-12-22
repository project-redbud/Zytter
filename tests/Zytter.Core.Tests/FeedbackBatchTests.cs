using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Buffs;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Heroes;
using Zytter.Core.Rules;

namespace Zytter.Core.Tests;

/// <summary>实机反馈批次回归：抵挡控制文案事件、斩杀线 AI、战斗不能用道具、溢出/零伤害日志、装备替换。</summary>
public class FeedbackBatchTests
{
    // ==================== 控制被抵挡（夜宴之声 / 复苏） ====================

    [Fact]
    public void BanquetBlockedControlEmitsStructuredEventWithRemainingUses()
    {
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 8 }, rosterB: new[] { 4 });
        var a = session.PlayerA.Current!;
        a.Equipment.Wear(EquipmentSlot.Z, 26); // 夜宴之声

        Assert.False(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));
        var first = session.Log.OfType<ControlBlockedEvent>().Last();
        Assert.Equal(BattleSide.A, first.Side);
        Assert.Equal("冰雪十字", first.SourceName);
        Assert.Equal(CombatStatus.Incapacitated, first.Control);
        Assert.Equal("夜宴之声", first.Blocker);
        Assert.Equal(2, first.RemainingUses);
        Assert.DoesNotContain(session.Log, e => e is ActionSkippedEvent);

        Assert.False(session.TryApplyControl(a, CombatStatus.Pacified, "天圆地方"));
        Assert.Equal(1, session.Log.OfType<ControlBlockedEvent>().Last().RemainingUses);

        Assert.False(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));
        var last = session.Log.OfType<ControlBlockedEvent>().Last();
        Assert.Equal(0, last.RemainingUses);
        Assert.Equal(3, session.PlayerA.NightBanquetUses);
        Assert.False(a.Equipment.IsWorn(26)); // 次数耗尽自动消失
    }

    [Fact]
    public void RevivalBlockedControlEmitsStructuredEvent()
    {
        var session = BattleTestHelper.CreateSession(seed: 2, rosterA: new[] { 4 }, rosterB: new[] { 8 });
        var a = session.PlayerA.Current!;
        session.ApplyRevival(a);

        Assert.False(session.TryApplyControl(a, CombatStatus.Pacified, "天圆地方"));
        var ev = session.Log.OfType<ControlBlockedEvent>().Last();
        Assert.Equal("复苏", ev.Blocker);
        Assert.Equal("天圆地方", ev.SourceName);
        Assert.Equal(CombatStatus.Pacified, ev.Control);
        Assert.True(ev.RemainingUses > 0);
        Assert.DoesNotContain(session.Log, e => e is ActionSkippedEvent);
    }

    // ==================== 战斗不能仍可用消耗品 ====================

    [Fact]
    public void PacifiedAllowsConsumablesButBlocksAttackAndSkills()
    {
        var session = BattleTestHelper.CreateSession(seed: 3, rosterA: new[] { 4 }, rosterB: new[] { 7 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        a.Stats.AddHp(-(a.Stats.Hp - 10));
        session.PlayerA.Box.Add(4); // 大回复药
        Assert.True(session.TryApplyControl(a, CombatStatus.Pacified, "天圆地方"));

        Assert.Throws<RuleViolationException>(() =>
            session.Execute(new SubmitActionCommand(BattleSide.A, new BasicAttackAction())));
        Assert.Throws<RuleViolationException>(() =>
            session.Execute(new SubmitActionCommand(BattleSide.A, new CastSkillAction(SkillSlot.Q))));

        var candidates = AiBrain.BuildActionCandidates(session, BattleSide.A);
        Assert.IsType<UseItemAction>(candidates[0]);

        session.Execute(new SubmitActionCommand(BattleSide.A, new UseItemAction(4)));
        Assert.True(session.HasPendingAction(BattleSide.A));
        session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(session, 5.01);
        Assert.Equal(21, a.Stats.Hp); // 10 + 11
    }

    [Fact]
    public void AiUsesLargePotionWhenPacifiedAndLowHealth()
    {
        var session = BattleTestHelper.CreateSession(seed: 31, rosterA: new[] { 4 }, rosterB: new[] { 7 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        a.Stats.AddHp(-(a.Stats.Hp - 10));
        session.PlayerA.Box.Add(4);
        session.TryApplyControl(a, CombatStatus.Pacified, "天圆地方");

        var candidate = AiBrain.BuildActionCandidates(session, BattleSide.A)[0];
        Assert.Equal(new UseItemAction(4), candidate);
    }

    // ==================== 伤害溢出 / 0 伤害日志 ====================

    [Fact]
    public void ZeroDamageSkillStillEmitsDamageEvent()
    {
        // 张可汐 Q（4 魔伤）打谢悠涵（魔抗 4）→ 0 伤害，也要输出事件
        var session = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 8 }, rosterB: new[] { 7 });
        BattleTestHelper.EnterActionPhase(session, 1);
        BattleTestHelper.PlayRound(session, new CastSkillAction(SkillSlot.Q), new SkipAction());

        Assert.Contains(session.Log, e => e is DamageDealtEvent
        {
            TargetSide: BattleSide.B,
            Amount: 0,
            Overflow: 0,
            Type: DamageType.Magical,
            Source: "冰雪十字",
        });
    }

    [Fact]
    public void OverflowDamageEventCarriesFullDamageAndOverflow()
    {
        var session = BattleTestHelper.CreateSession(seed: 6, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        var target = session.PlayerB.Current!;
        target.Stats.AddHp(-(target.Stats.Hp - 5)); // 5 血

        DamageCalculator.True(session, target, 12, "测试真伤");

        Assert.Contains(session.Log, e => e is DamageDealtEvent
        {
            TargetSide: BattleSide.B,
            Amount: 5,
            Overflow: 7,
            Type: DamageType.True,
            Source: "测试真伤",
        });
        Assert.Equal(0, target.Stats.Hp);
    }

    // ==================== 斩杀线模型 & AI 决策 ====================

    [Fact]
    public void LethalityModelDetectsMageBurstAndReducesItWithMoonCloak()
    {
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 4 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;
        b.Equipment.Wear(EquipmentSlot.Z, 27); // 二阶红月：流星每次伤害附加 14% 最大生命魔伤

        a.Stats.AddHp(-(a.Stats.Hp - 10));
        var before = AiLethality.Assess(session, BattleSide.A);
        Assert.Equal(LethalityLevel.Lethal, before.Level);
        Assert.True(before.MagicThreat > before.PhysicalThreat);
        Assert.True(before.MagicDominant);

        a.Equipment.Wear(EquipmentSlot.X, 21); // 圣月斗篷 +3 魔抗
        var after = AiLethality.Assess(session, BattleSide.A);
        Assert.True(after.EstimatedDamage < before.EstimatedDamage);
        Assert.NotEqual(LethalityLevel.Lethal, after.Level);
    }

    [Fact]
    public void ZhangKeXiSkipsTideChoiceStackingWhenLethal()
    {
        // 张可汐 8 血面对单数回合的郑心予流星+二阶红月（16 伤）→ 不叠汐之抉择，改放冰雪十字控制
        var session = BattleTestHelper.CreateSession(seed: 8, rosterA: new[] { 8 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(session, 5);
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;
        b.Equipment.Wear(EquipmentSlot.Z, 27);
        a.Stats.AddHp(-(a.Stats.Hp - 8));

        var cast = Assert.IsType<CastSkillAction>(AiBrain.BuildActionCandidates(session, BattleSide.A)[0]);
        Assert.Equal(SkillSlot.Q, cast.Slot);
    }

    [Fact]
    public void ZhangKeXiConsumesEnemyBanquetWithQInsteadOfTideChoice()
    {
        var session = BattleTestHelper.CreateSession(seed: 9, rosterA: new[] { 8 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 4);
        session.PlayerB.Current!.Equipment.Wear(EquipmentSlot.Z, 26); // 敌方夜宴之声

        var cast = Assert.IsType<CastSkillAction>(AiBrain.BuildActionCandidates(session, BattleSide.A)[0]);
        Assert.Equal(SkillSlot.Q, cast.Slot);
    }

    [Fact]
    public void LiuXiaoShiDoesNotDumpAllManaIntoTideStackingWhenLethal()
    {
        // 刘晓释 5 血面对罗天杰暴怒（6 伤致命）：不无脑解放真名，先用 Q 提升蓝上限准备魔王怒
        var session = BattleTestHelper.CreateSession(seed: 10, rosterA: new[] { 2 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 2);
        var a = session.PlayerA.Current!;
        a.Stats.AddHp(-(a.Stats.Hp - 5));

        var action = AiBrain.BuildActionCandidates(session, BattleSide.A)[0];
        var cast = Assert.IsType<CastSkillAction>(action);
        Assert.NotEqual(SkillSlot.W, cast.Slot);
        Assert.Equal(SkillSlot.Q, cast.Slot);
    }

    [Fact]
    public void VictoriaSkipsAnthemWhenThreatened()
    {
        // 维多利娜 6 血面对郑心予流星（10 伤致命）：安全时起手圣歌，致命时改为普攻苟住
        var session = BattleTestHelper.CreateSession(seed: 11, rosterA: new[] { 12 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        Assert.Equal(SkillSlot.W, Assert.IsType<CastSkillAction>(AiBrain.BuildActionCandidates(session, BattleSide.A)[0]).Slot);

        a.Stats.AddHp(-(a.Stats.Hp - 6));
        Assert.IsType<BasicAttackAction>(AiBrain.BuildActionCandidates(session, BattleSide.A)[0]);
    }

    [Fact]
    public void MageBuysHandbookAgainstHighMagicResistanceAndPurpleMoonOtherwise()
    {
        // 敌方魔抗高（苏璟静 adf 3）→ 优先新叶手札
        var high = BattleTestHelper.CreateSession(seed: 12, rosterA: new[] { 9 }, rosterB: new[] { 11 });
        BattleTestHelper.EnterActionPhase(high, 5);
        BattleTestHelper.PlayRound(high, new SkipAction(), new SkipAction());
        SetGold(high.PlayerA, 20);
        new AiDriver().TickBattle(high, BattleSide.A, Guid.NewGuid());
        Assert.Contains(18, high.PlayerA.Box.Items); // 新叶手札
        Assert.DoesNotContain(13, high.PlayerA.Box.Items);

        // 敌方魔抗低（郑心予 adf 2）→ 优先紫月神杖
        var low = BattleTestHelper.CreateSession(seed: 13, rosterA: new[] { 9 }, rosterB: new[] { 9 });
        BattleTestHelper.EnterActionPhase(low, 5);
        BattleTestHelper.PlayRound(low, new SkipAction(), new SkipAction());
        SetGold(low.PlayerA, 21);
        new AiDriver().TickBattle(low, BattleSide.A, Guid.NewGuid());
        Assert.Contains(13, low.PlayerA.Box.Items); // 紫月神杖
        Assert.DoesNotContain(18, low.PlayerA.Box.Items);
    }

    // ==================== 金币掠夺 ====================

    [Fact]
    public void PlunderTriggersExactlyOncePerFifteenPhysicalDamage()
    {
        var session = BattleTestHelper.CreateSession(seed: 20, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;
        session.PlayerB.Wallet.Add(10);

        // 累计 14 点：还不掠夺
        DamageCalculator.PhysicalSkill(session, a, b, 14, source: "测试物理");
        Assert.Equal(0, session.PlayerA.Wallet.Gold);
        Assert.Equal(10, session.PlayerB.Wallet.Gold);

        // 再 1 点累计到 15：恰好掠夺 1 金币（不要求 16，也不会因双计数掠夺 2）
        DamageCalculator.PhysicalSkill(session, a, b, 1, source: "测试物理");
        Assert.Equal(1, session.PlayerA.Wallet.Gold);
        Assert.Equal(9, session.PlayerB.Wallet.Gold);
        Assert.Equal(0, session.PlayerA.PhysicalDamageDealt);
        Assert.Equal(0, session.PlayerA.PhysicalDamageTaken);

        // 单次 45 物理伤害（含溢出）→ 立即掠夺 3 金币，余数清零
        int hpBefore = b.Stats.Hp;
        DamageCalculator.PhysicalSkill(session, a, b, 45, source: "测试物理");
        Assert.True(b.Stats.Hp < hpBefore);
        Assert.Equal(4, session.PlayerA.Wallet.Gold);
        Assert.Equal(6, session.PlayerB.Wallet.Gold);
        Assert.Equal(0, session.PlayerA.PhysicalDamageDealt);
    }

    [Fact]
    public void PlunderKeepsGoldConservationEvenWhenDefenderHasNoGold()
    {
        var session = BattleTestHelper.CreateSession(seed: 21, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;

        session.AccumulatePlunder(a, b, 15);

        Assert.Equal(1, session.PlayerA.Wallet.Gold);
        Assert.Equal(-1, session.PlayerB.Wallet.Gold); // 原版 gold-- 允许透支为负
        var events = session.Log.OfType<GoldChangedEvent>().ToList();
        Assert.Contains(events, e => e.Side == BattleSide.B && e.Gold == -1 && e.Delta == -1);
        Assert.Contains(events, e => e.Side == BattleSide.A && e.Gold == 1 && e.Delta == 1);
    }

    private static void SetGold(BattlePlayer player, int target)
    {
        int diff = target - player.Wallet.Gold;
        if (diff > 0) player.Wallet.Add(diff);
        else if (diff < 0) player.Wallet.Spend(-diff);
    }
}
