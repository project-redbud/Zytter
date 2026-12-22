using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Buffs;
using Zytter.Core.Common;
using Zytter.Core.Data;
using Zytter.Core.Heroes;
using Zytter.Core.Rules;

namespace Zytter.Core.Tests;

/// <summary>复苏类道具增强回归：解除九种不良效果、下一回合免控（三种硬控）、道具/文本/加时禁购。</summary>
public class ReviveEnhancementTests
{
    // ==================== 清除多种控制类不良效果 ====================

    [Theory]
    [InlineData(CombatStatus.Incapacitated, "ice_cross", "冰雪十字")]
    [InlineData(CombatStatus.Incapacitated, "wind_barrier_stun", "风之结界")]
    [InlineData(CombatStatus.Limited, "wind_barrier_lim", "风之结界")]
    [InlineData(CombatStatus.Pacified, "round_square", "天圆地方")]
    [InlineData(CombatStatus.Pacified, "rift", "裂缝")]
    public void ReviveClearsControlStatusAndBuff(CombatStatus control, string buffId, string source)
    {
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;

        Assert.True(session.TryApplyControl(a, control, source));
        session.ApplyBuff(a, session.Catalog.GetBuff(buffId), 1, -1, BuffApplyMode.Keep);
        Assert.True(a.Status.Has(control));
        Assert.True(a.Buffs.Has(buffId));

        session.ClearNegativeEffects(a);
        Assert.Equal(CombatStatus.None, a.Status);
        Assert.False(a.Buffs.Has(buffId));
        Assert.False(a.State.ContainsKey("control_until_rend"));
    }

    [Fact]
    public void ReviveClearsLoveFlowerSilenceAndExploitationDefenseDown()
    {
        var session = BattleTestHelper.CreateSession(seed: 2, rosterA: new[] { 9 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        double baseDef = StatsResolver.Defense(session, a);

        // 强力剥削：护甲 -4
        session.ApplyBuff(a, session.Catalog.GetBuff("exploitation"), 1, 3, BuffApplyMode.Refresh);
        Assert.Equal(baseDef - 4, StatsResolver.Defense(session, a));

        // 予恋之花（敌方视角）：施法不能
        session.ApplyBuff(a, session.Catalog.GetBuff("love_flower_enemy"), 1, 2, BuffApplyMode.Extend);
        Assert.True(a.Status.Has(CombatStatus.Silenced));
        Assert.False(a.Status.CanCast());

        session.ClearNegativeEffects(a);
        Assert.False(a.Buffs.Has("exploitation"));
        Assert.Equal(baseDef, StatsResolver.Defense(session, a));
        Assert.False(a.Buffs.Has("love_flower_enemy"));
        Assert.Equal(CombatStatus.None, a.Status);
        Assert.True(a.Status.CanCast());
    }

    [Fact]
    public void ReviveClearsBurnAndPreventsFollowingBurnTicks()
    {
        var session = BattleTestHelper.CreateSession(seed: 3, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        a.State["burn_stacks"] = 3;
        a.State["burn_caster"] = a.Id;
        session.ApplyBuff(a, session.Catalog.GetBuff("burn"), 3, -1, BuffApplyMode.Keep);
        double hpBefore = a.Stats.Hp;

        session.ClearNegativeEffects(a);
        Assert.False(a.Buffs.Has("burn"));
        Assert.False(a.State.ContainsKey("burn_stacks"));
        Assert.False(a.State.ContainsKey("burn_caster"));

        // 清除后回合末灼烧不再掉血
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.DoesNotContain(session.Log.OfType<DamageDealtEvent>(), e => e.Source == "灼烧");
        Assert.True(a.Stats.Hp >= hpBefore - 1); // 仅可能受其他战斗效果影响（双方均放弃行动则不掉血）
    }

    [Fact]
    public void ReviveRestoresStolenArmorFromStarRush()
    {
        // A=杨圣诺(3) 对 B=张枫(5)：第 1 回合新星冲刺，第 2 回合偷甲生效后用复苏解除
        var session = BattleTestHelper.CreateSession(seed: 4, rosterA: new[] { 3 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var ysn = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        int casterDef = ysn.Stats.Defense;
        int targetDef = target.Stats.Defense;

        BattleTestHelper.PlayRound(session, new CastSkillAction(SkillSlot.Q), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 2);
        Assert.Equal(casterDef + 3, ysn.Stats.Defense);
        Assert.Equal(targetDef - 3, target.Stats.Defense);
        Assert.True(ysn.Buffs.Has("star_rush_steal"));
        Assert.True(target.Buffs.Has("star_rush_stolen"));

        session.PlayerB.Box.Add(5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new UseItemAction(5));

        Assert.Equal(casterDef, ysn.Stats.Defense);
        Assert.Equal(targetDef, target.Stats.Defense);
        Assert.False(ysn.Buffs.Has("star_rush_steal"));
        Assert.False(target.Buffs.Has("star_rush_stolen"));

        // 后续回合不会再重复扣回/归还
        BattleTestHelper.EnterActionPhase(session, 3);
        Assert.Equal(casterDef, ysn.Stats.Defense);
        Assert.Equal(targetDef, target.Stats.Defense);
    }

    [Fact]
    public void ReviveClearsOracleRuleAndViolationPenaltyIsPermanent()
    {
        // 1) 规则生效期间解除 → 不算违规、不扣护甲
        var session = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 4 }, rosterB: new[] { 12 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        double defBefore = StatsResolver.Defense(session, a);
        session.ApplyBuff(a, session.Catalog.GetBuff("oracle"), 1, -1, BuffApplyMode.Keep);
        a.State["oracle_rule"] = 1; // 必须普攻
        session.PlayerA.Box.Add(5);

        var lastOracleInfos = new List<int>();
        session.EventEmitted += e => { if (e is SkillInfoEvent { Key: "oracle" } info) lastOracleInfos.Add(info.Value); };

        BattleTestHelper.PlayRound(session, new UseItemAction(5), new SkipAction());

        Assert.False(a.Buffs.Has("oracle"));
        Assert.False(a.State.ContainsKey("oracle_rule"));
        Assert.Equal(defBefore, StatsResolver.Defense(session, a));
        Assert.DoesNotContain(session.Log.OfType<SkillInfoEvent>(), e => e.Key == "oracle_result" && e.Value == 1);
        Assert.Equal(0, lastOracleInfos.Last()); // 清除后同步神谕展示为 0

        // 2) 已违反神谕永久损失护甲 → 复苏不能返还
        var violated = BattleTestHelper.CreateSession(seed: 6, rosterA: new[] { 4 }, rosterB: new[] { 12 });
        BattleTestHelper.EnterActionPhase(violated, 1);
        var v = violated.PlayerA.Current!;
        double vDefBefore = StatsResolver.Defense(violated, v);
        violated.ApplyBuff(v, violated.Catalog.GetBuff("oracle"), 1, -1, BuffApplyMode.Keep);
        v.State["oracle_rule"] = 1;
        violated.Execute(new SubmitActionCommand(BattleSide.A, new SkipAction())); // 规则=必须普攻，违反
        double vDefAfterViolation = StatsResolver.Defense(violated, v);
        Assert.Equal(vDefBefore - 2, vDefAfterViolation);
        Assert.False(v.Buffs.Has("oracle"));

        violated.ClearNegativeEffects(v);
        Assert.Equal(vDefAfterViolation, StatsResolver.Defense(violated, v));
    }

    [Fact]
    public void ReviveCancelsPendingWindBarrierLimited()
    {
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 5 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        session.ScheduleWindBarrier(BattleSide.A); // 风之结界 70% 追加：数回合后挂行动受限
        session.ClearNegativeEffects(a);

        for (int round = 2; round <= 5; round++)
        {
            BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
            BattleTestHelper.EnterActionPhase(session, round);
            Assert.Equal(CombatStatus.None, a.Status);
        }
    }

    // ==================== 下一回合免控保护 ====================

    [Fact]
    public void RevivalGuardsAllFiveControls()
    {
        var session = BattleTestHelper.CreateSession(seed: 8, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        session.ApplyRevival(a);

        Assert.False(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));
        Assert.False(session.TryApplyControl(a, CombatStatus.Limited, "风之结界"));
        Assert.False(session.TryApplyControl(a, CombatStatus.Pacified, "天圆地方"));
        Assert.False(session.TryApplyControl(a, CombatStatus.Disarmed, "攻击限制"));
        Assert.False(session.TryApplyControl(a, CombatStatus.Silenced, "予恋之花"));
        var blocked = session.Log.OfType<ControlBlockedEvent>().Where(e => e.Side == BattleSide.A).ToList();
        Assert.Equal(5, blocked.Count);
        Assert.All(blocked, e => Assert.Equal("复苏", e.Blocker));
        Assert.All(blocked, e => Assert.True(e.RemainingUses > 0));
        Assert.Equal(CombatStatus.None, a.Status);
        Assert.DoesNotContain(session.Log.OfType<ActionSkippedEvent>(), e => e.Side == BattleSide.A);
    }

    [Fact]
    public void RevivalDoesNotBlockDemonicRageTrueKill()
    {
        // B=刘晓释(2) 魔王怒 100% 概率秒杀：复苏无法抵挡
        var session = BattleTestHelper.CreateSession(seed: 9, rosterA: new[] { 4, 5 }, rosterB: new[] { 2 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;
        session.ApplyRevival(a);
        b.GetSkill(SkillSlot.E)!.SetState("kill_chance", 100);
        b.Stats.AddMaxMp(10); // 魔王怒需 4 蓝（原版需界限突破提高上限），测试直接补足上限与蓝量
        b.Stats.AddMp(10);

        BattleTestHelper.PlayRound(session, new SkipAction(), new CastSkillAction(SkillSlot.E));

        Assert.Contains(session.Log.OfType<DamageDealtEvent>(), e => e.Source == "魔王怒" && e.TargetSide == BattleSide.A);
        Assert.Equal(0, a.Stats.Hp); // 复苏挡不住魔王怒：生命被清空（后续延迟换人/终局）
        Assert.True(a.IsDead);
    }

    [Fact]
    public void BlockedControlDoesNotBreakHourglassForRevivalOrNightBanquet()
    {
        // 复苏抵挡：时光沙漏不破碎
        var s1 = BattleTestHelper.CreateSession(seed: 10, rosterA: new[] { 7 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(s1, 1);
        var a1 = s1.PlayerA.Current!;
        s1.ApplyBuff(a1, s1.Catalog.GetBuff("hourglass"), 1, -1, BuffApplyMode.Keep);
        a1.State["hourglass_rounds"] = 3;
        s1.ApplyRevival(a1);
        Assert.False(s1.TryApplyControl(a1, CombatStatus.Incapacitated, "冰雪十字"));
        Assert.True(a1.Buffs.Has("hourglass"));
        Assert.Equal(3, (int)a1.State["hourglass_rounds"]);
        Assert.DoesNotContain(s1.Log.OfType<DamageDealtEvent>(), e => e.Source == "时光沙漏");

        // 夜宴之声抵挡：时光沙漏同样不破碎
        var s2 = BattleTestHelper.CreateSession(seed: 11, rosterA: new[] { 7 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(s2, 1);
        var a2 = s2.PlayerA.Current!;
        a2.Equipment.Wear(EquipmentSlot.Z, 26); // 夜宴之声
        s2.ApplyBuff(a2, s2.Catalog.GetBuff("hourglass"), 1, -1, BuffApplyMode.Keep);
        a2.State["hourglass_rounds"] = 3;
        Assert.False(s2.TryApplyControl(a2, CombatStatus.Pacified, "天圆地方"));
        var ev = s2.Log.OfType<ControlBlockedEvent>().Last();
        Assert.Equal("夜宴之声", ev.Blocker);
        Assert.Equal(2, ev.RemainingUses);
        Assert.True(a2.Buffs.Has("hourglass"));
        Assert.Equal(3, (int)a2.State["hourglass_rounds"]);
        Assert.DoesNotContain(s2.Log.OfType<DamageDealtEvent>(), e => e.Source == "时光沙漏");
    }

    // ==================== 使用复苏道具（行动阶段 / 准备阶段） ====================

    [Fact]
    public void UseReviveItemClearsDebuffsAndGrantsNextRoundImmunity()
    {
        var session = BattleTestHelper.CreateSession(seed: 12, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        a.Stats.AddHp(-(a.Stats.Hp - 15)); // 高于低血保底阈值（15 > 12.3），便于断言 HP 变化
        a.State["burn_stacks"] = 3;
        a.State["burn_caster"] = a.Id;
        session.ApplyBuff(a, session.Catalog.GetBuff("burn"), 3, -1, BuffApplyMode.Keep);
        session.ApplyBuff(a, session.Catalog.GetBuff("exploitation"), 1, 3, BuffApplyMode.Refresh);
        session.PlayerA.Box.Add(5);

        BattleTestHelper.PlayRound(session, new UseItemAction(5), new SkipAction());

        Assert.False(session.PlayerA.Box.Contains(5));
        Assert.Contains(session.Log.OfType<ItemUsedEvent>(), e => e.Side == BattleSide.A && e.ItemId == 5);
        Assert.False(a.Buffs.Has("burn"));
        Assert.False(a.Buffs.Has("exploitation"));
        Assert.False(a.State.ContainsKey("burn_stacks"));
        Assert.Equal(15, a.Stats.Hp); // 复苏胶囊不回血；灼烧已清除

        // 行动阶段使用：覆盖当前余下 + 下一回合
        BattleTestHelper.EnterActionPhase(session, 2);
        Assert.True(a.Buffs.Has("revival"));
        Assert.Equal(1, a.Buffs.Get("revival")!.RemainingRounds);
        Assert.False(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));

        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 3);
        Assert.False(a.Buffs.Has("revival"));
        Assert.True(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));
    }

    [Fact]
    public void RevivePlusHealsFiveAndClearsAllDebuffs()
    {
        var session = BattleTestHelper.CreateSession(seed: 13, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        a.Stats.AddHp(-(a.Stats.Hp - 15));
        a.State["burn_stacks"] = 3;
        a.State["burn_caster"] = a.Id;
        session.ApplyBuff(a, session.Catalog.GetBuff("burn"), 3, -1, BuffApplyMode.Keep);
        session.PlayerA.Box.Add(6);

        BattleTestHelper.PlayRound(session, new UseItemAction(6), new SkipAction());

        Assert.Equal(20, a.Stats.Hp); // 15 + 5
        Assert.Contains(session.Log.OfType<HealedEvent>(), e => e.Side == BattleSide.A && e.Amount == 5 && e.Source == "高级复苏胶囊");
        Assert.False(a.Buffs.Has("burn"));
        Assert.False(session.PlayerA.Box.Contains(6));
        Assert.True(a.Buffs.Has("revival"));
    }

    [Fact]
    public void PrepareReviveChoiceOnlyPromptsLimitedWhenHoldingReviveItem()
    {
        // 1) 行动受限 + 持有复苏道具：准备阶段 10 秒询问，使用后本回合可正常行动且免控 1 回合
        var session = BattleTestHelper.CreateSession(seed: 14, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        var a = session.PlayerA.Current!;
        session.PlayerA.Box.Add(5);
        Assert.True(session.TryApplyControl(a, CombatStatus.Limited, "风之结界"));
        BattleTestHelper.Tick(session, 20.01);
        Assert.Equal(BattlePhase.Prepare, session.Phase);
        Assert.Equal(1, session.Round);
        Assert.True(session.PhaseRemainingSeconds > 9.5); // 10 秒询问窗口

        session.Execute(new ReviveChoiceCommand(BattleSide.A, ReviveChoice.UseRevive));
        Assert.Equal(CombatStatus.None, a.Status);
        Assert.True(a.Buffs.Has("revival"));
        Assert.Equal(1, a.Buffs.Get("revival")!.RemainingRounds);
        Assert.False(session.PlayerA.Box.Contains(5));

        BattleTestHelper.Tick(session, 10.01);
        Assert.Equal(BattlePhase.Action, session.Phase);
        Assert.False(session.HasPendingAction(BattleSide.A)); // 已解除控制，不再被自动放弃
        Assert.False(session.TryApplyControl(a, CombatStatus.Incapacitated, "冰雪十字"));

        // 2) 行动受限但未持有复苏道具：不开启询问窗口（按普通 3 秒准备）
        var sNoItem = BattleTestHelper.CreateSession(seed: 15, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        var aNoItem = sNoItem.PlayerA.Current!;
        Assert.True(sNoItem.TryApplyControl(aNoItem, CombatStatus.Limited, "风之结界"));
        BattleTestHelper.Tick(sNoItem, 20.01);
        Assert.Equal(BattlePhase.Prepare, sNoItem.Phase);
        Assert.True(sNoItem.PhaseRemainingSeconds <= 3.0);

        // 3) 完全行动不能：即使持有复苏道具也不询问（窗口 3 秒），准备阶段复苏选择被拒绝
        var sIncap = BattleTestHelper.CreateSession(seed: 16, rosterA: new[] { 4 }, rosterB: new[] { 8 });
        var aIncap = sIncap.PlayerA.Current!;
        sIncap.PlayerA.Box.Add(6);
        Assert.True(sIncap.TryApplyControl(aIncap, CombatStatus.Incapacitated, "冰雪十字"));
        BattleTestHelper.Tick(sIncap, 20.01);
        Assert.Equal(BattlePhase.Prepare, sIncap.Phase);
        Assert.True(sIncap.PhaseRemainingSeconds <= 3.0);
        var ex = Assert.Throws<RuleViolationException>(() =>
            sIncap.Execute(new ReviveChoiceCommand(BattleSide.A, ReviveChoice.UseRevivePlus)));
        Assert.Equal("not_limited", ex.Reason);
        Assert.Contains(6, sIncap.PlayerA.Box.Items);
        Assert.Equal(CombatStatus.Incapacitated, aIncap.Status);

        BattleTestHelper.Tick(sIncap, 3.01);
        Assert.Equal(BattlePhase.Action, sIncap.Phase);
        Assert.True(sIncap.HasPendingAction(BattleSide.A)); // 完全行动不能仍自动跳过行动
    }

    [Fact]
    public void PrepareReviveChoiceRejectedWhenNoAffliction()
    {
        var session = BattleTestHelper.CreateSession(seed: 16, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.Tick(session, 20.01);
        Assert.Equal(BattlePhase.Prepare, session.Phase);
        var ex = Assert.Throws<RuleViolationException>(() =>
            session.Execute(new ReviveChoiceCommand(BattleSide.A, ReviveChoice.Cancel)));
        Assert.Equal("not_limited", ex.Reason);
    }

    [Fact]
    public void AiUsesReviveCapsuleWhenLimitedAtPrepare()
    {
        var session = BattleTestHelper.CreateSession(seed: 17, rosterA: new[] { 4 }, rosterB: new[] { 8 });
        var a = session.PlayerA.Current!;
        session.PlayerA.Box.Add(5);
        Assert.True(session.TryApplyControl(a, CombatStatus.Limited, "风之结界"));
        BattleTestHelper.Tick(session, 20.01);
        Assert.Equal(BattlePhase.Prepare, session.Phase);

        new AiDriver().TickBattle(session, BattleSide.A, Guid.NewGuid());

        Assert.Equal(CombatStatus.None, a.Status);
        Assert.True(a.Buffs.Has("revival"));
        Assert.False(session.PlayerA.Box.Contains(5));

        // 完全行动不能：AI 不会在准备阶段使用复苏（不支持该询问）
        var s2 = BattleTestHelper.CreateSession(seed: 18, rosterA: new[] { 4 }, rosterB: new[] { 8 });
        var a2 = s2.PlayerA.Current!;
        s2.PlayerA.Box.Add(5);
        Assert.True(s2.TryApplyControl(a2, CombatStatus.Incapacitated, "冰雪十字"));
        BattleTestHelper.Tick(s2, 20.01);
        Assert.Equal(BattlePhase.Prepare, s2.Phase);
        new AiDriver().TickBattle(s2, BattleSide.A, Guid.NewGuid());
        Assert.Equal(CombatStatus.Incapacitated, a2.Status);
        Assert.Contains(5, s2.PlayerA.Box.Items);
        Assert.False(a2.Buffs.Has("revival"));
    }

    // ==================== 商店 / 价格 / 文本 ====================

    [Fact]
    public void ReviveItemsKeepPriceAndCannotBeBoughtInOvertime()
    {
        var catalog = GameDataCatalog.LoadDefault();
        Assert.Equal(3, catalog.GetItem(5).Gold);
        Assert.Equal(5, catalog.GetItem(6).Gold);

        // 加时赛（InitialRoundLimit=6 → 第 6 回合商店即 NextRound >= 6）：复苏类同属回复类不可购买
        var overtime = BattleTestHelper.CreateSession(
            seed: 18, rosterA: new[] { 4 }, rosterB: new[] { 5 },
            config: new BattleConfig { InitialRoundLimit = 6 });
        BattleTestHelper.EnterActionPhase(overtime, 5);
        BattleTestHelper.PlayRound(overtime, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, overtime.Phase);
        overtime.PlayerA.Wallet.Add(20);

        foreach (int itemId in new[] { 5, 6 })
        {
            var ex = Assert.Throws<RuleViolationException>(() =>
                overtime.Execute(new ShopPurchaseCommand(BattleSide.A, itemId)));
            Assert.Equal("overtime_no_recovery", ex.Reason);
        }
        // 非回复类装备仍可购买
        overtime.Execute(new ShopPurchaseCommand(BattleSide.A, 20));
        Assert.Contains(20, overtime.PlayerA.Box.Items);
    }

    [Fact]
    public void ReviveItemsCanBeBoughtInNormalShop()
    {
        var session = BattleTestHelper.CreateSession(seed: 19, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Equal(BattlePhase.Shop, session.Phase);
        session.PlayerA.Wallet.Add(20);
        int goldBefore = session.PlayerA.Wallet.Gold;

        session.Execute(new ShopPurchaseCommand(BattleSide.A, 5));
        Assert.Contains(5, session.PlayerA.Box.Items);
        Assert.Equal(goldBefore - 3, session.PlayerA.Wallet.Gold);

        session.Execute(new ShopPurchaseCommand(BattleSide.A, 6));
        Assert.Contains(6, session.PlayerA.Box.Items);
        Assert.Equal(goldBefore - 8, session.PlayerA.Wallet.Gold);
    }

    [Fact]
    public void LimitPurchaseTextsAndReviveDescriptionsUpdated()
    {
        var catalog = GameDataCatalog.LoadDefault();
        Assert.Contains("每局限购1次", catalog.GetItem(1).Describe);
        Assert.Contains("每局限购3次", catalog.GetItem(2).Describe);
        Assert.DoesNotContain("每次限购", catalog.GetItem(1).Describe);
        Assert.DoesNotContain("每次限购", catalog.GetItem(2).Describe);

        string reviveDesc = catalog.GetItem(5).Describe;
        Assert.Contains("下一回合内免受", reviveDesc);
        Assert.Contains("解除全部不良效果", reviveDesc);
        Assert.Contains("神谕的规则", reviveDesc);
        Assert.Contains("施法不能", reviveDesc);
        Assert.Contains("攻击不能", reviveDesc);
        Assert.Contains("下一回合内免受", catalog.GetItem(6).Describe);
        Assert.Contains("解除全部不良效果", catalog.GetItem(6).Describe);
        Assert.Contains("施法不能", catalog.GetItem(6).Describe);
        Assert.Contains("攻击不能", catalog.GetItem(6).Describe);
    }
}
