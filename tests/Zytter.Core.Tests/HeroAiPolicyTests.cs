using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Data;

namespace Zytter.Core.Tests;

/// <summary>逐英雄 AI 攻略决策表测试（奕阳概率/刘晓释双流派/谢悠涵交替/苏璟静连招等）。</summary>
public class HeroAiPolicyTests
{
    private static BattleSession NewActionSession(int heroA, int heroB, ulong seed = 7)
    {
        var session = BattleTestHelper.CreateSession(seed, new[] { heroA }, new[] { heroB });
        BattleTestHelper.EnterActionPhase(session, 1);
        return session;
    }

    private static PlayerAction First(BattleSession session, BattleSide side = BattleSide.A) =>
        AiBrain.BuildActionCandidates(session, side)[0];

    private static void Play(BattleSession session, PlayerAction actionA)
    {
        session.Execute(new SubmitActionCommand(BattleSide.A, actionA));
        // 敌方被控制时 BeginActionPhase 已自动锁定放弃，不再重复提交
        if (session.Phase == BattlePhase.Action && !session.HasPendingAction(BattleSide.B))
            session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(session, 5.01);
    }

    private static void GotoRound(BattleSession session, int round) =>
        BattleTestHelper.EnterActionPhase(session, round);

    // ==================== 奕阳 ====================

    [Fact]
    public void YiYangUsesActionPowerDigitForShadowStrike()
    {
        // 行动力 4 → +5 到 9：暗影之刺 100% 必中，优先 W
        var session = NewActionSession(1, 4);
        var me = session.PlayerA.Current!;
        me.Stats.AddActionPower(5);

        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.W, cast.Slot);
        Assert.Equal(2, AiBrain.ChooseCrystalBranch(session, BattleSide.A)); // 结晶2：烈日之箭 100%
    }

    [Fact]
    public void YiYangUsesSolarArrowWhenEnemyHpEndsWithNine()
    {
        // 敌方生命 19（个位 9）→ 烈日之箭 100% 命中，且 E 概率仅 20% 不优先
        var session = NewActionSession(1, 4);
        var enemy = session.PlayerB.Current!;
        enemy.Stats.AddHp(-(enemy.Stats.Hp - 19));

        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.Q, cast.Slot);
    }

    [Fact]
    public void YiYangCastsSlaughterWindWhenOwnHpEndsWithNine()
    {
        // 自身生命 19（个位 9）→ 屠杀之风 100% 成功，优先挂 buff 强化后续灼烧/暗影之刺
        var session = NewActionSession(1, 4);
        var me = session.PlayerA.Current!;
        me.Stats.AddHp(-(me.Stats.Hp - 19));

        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.E, cast.Slot);
    }

    [Fact]
    public void YiYangFallsBackToBasicAttackWhenOddsNotWorthIt()
    {
        // 敌方罗天杰 33 血（个位 3 → Q 40%）、行动力 4（W 50%）、自身满血（E 20%）：
        // 技能期望均低于普攻确定伤害 5，应直接普攻而不是继续赌概率
        var session = NewActionSession(1, 4);
        Assert.IsType<BasicAttackAction>(First(session));
    }

    [Fact]
    public void YiYangWithBadgeReachesActionPowerSevenBeforeSlaughterWind()
    {
        var session = NewActionSession(1, 4);
        var me = session.PlayerA.Current!;
        me.Equipment.Wear(EquipmentSlot.Z, 27); // 二阶红月：不改行动力
        me.Equipment.Wear(EquipmentSlot.X, 25); // 学生会的会徽：行动力 +3
        Assert.Equal(7.0, Zytter.Core.Rules.StatsResolver.ActionPower(session, me), 3); // 4 + 3；再挂屠杀之风 +2 → 9
    }

    // ==================== 刘晓释 ====================

    [Fact]
    public void LiuXiaoShiSoftEnemyTakesSnipeRouteQThenE()
    {
        // 敌方谢悠涵（软输出）→ 秒杀路线：先 Q 解锁蓝上限，再 E 魔王怒
        var session = NewActionSession(2, 7);
        var me = session.PlayerA.Current!;

        var first = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.Q, first.Slot);

        me.Stats.AddMaxMp(1);
        me.Stats.AddMp(10);
        var second = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.E, second.Slot);
    }

    [Fact]
    public void LiuXiaoShiHardEnemyWithPhysicalGearTakesLiberationRouteW()
    {
        // 敌方罗天杰（强硬物理输出）→ 解放真名路线：有 W 放 W 叠层
        var session = NewActionSession(2, 4);
        var me = session.PlayerA.Current!;
        me.Stats.AddMp(0); // MP3 足够放 W(3)
        Assert.Equal(3, me.Stats.Mp);

        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.W, cast.Slot);
    }

    // ==================== 杨圣诺 / 张枫 / 郈与却 / 罗天杰 ====================

    [Fact]
    public void YangShengNuoOpensWithChainWThenQ()
    {
        // 蓝 12 足够 W+Q：星辰陨落搭配新星冲刺打小爆发
        var session = NewActionSession(3, 4);
        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.W, cast.Slot);
        Assert.True(cast.ChainQ);
    }

    [Fact]
    public void ZhangFengHoldsManaForJudgmentSlash()
    {
        // 敌方损失 23 生命：审判之斩约 15 伤，远高于普攻，优先 E
        var session = NewActionSession(5, 4);
        var enemy = session.PlayerB.Current!;
        enemy.Stats.AddHp(-(enemy.Stats.Hp - 10));

        var cast = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.E, cast.Slot);
    }

    [Fact]
    public void HouYuQueFollowsRThenWComboAndPicksStarMiracle()
    {
        // 基础连招 R → W → 普攻；无物理装时结晶选星月奇迹（2）
        var session = NewActionSession(6, 4);
        var first = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.R, first.Slot);

        Play(session, first);
        GotoRound(session, 2);
        var second = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.W, second.Slot);

        Assert.Equal(2, AiBrain.ChooseCrystalBranch(session, BattleSide.A));
    }

    [Fact]
    public void LuoTianJieUsesBoneBreakerOnlyAfterPhysicalGearFormed()
    {
        // 未成形（+3 攻）：不推荐断骨剑，蓝 5 先放暴怒
        var s1 = NewActionSession(4, 4, seed: 11);
        s1.PlayerA.Current!.Equipment.Wear(EquipmentSlot.Z, 14); // 红月 +3 攻
        var notFormed = First(s1);
        Assert.NotEqual(SkillSlot.E, Assert.IsType<CastSkillAction>(notFormed).Slot);

        // 成形（红月 +3 + 猎杀者 +4 = +7 攻）且已上场 ≥2 回合：优先断骨剑
        var s2 = NewActionSession(4, 4, seed: 12);
        var me = s2.PlayerA.Current!;
        me.Equipment.Wear(EquipmentSlot.Z, 14);
        me.Equipment.Wear(EquipmentSlot.X, 17);
        s2.Execute(new SubmitActionCommand(BattleSide.A, new SkipAction()));
        s2.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(s2, 5.01);
        GotoRound(s2, 2);

        var cast = Assert.IsType<CastSkillAction>(First(s2));
        Assert.Equal(SkillSlot.E, cast.Slot);
    }

    // ==================== 谢悠涵 / 张可汐 / 郑心予 / 刘珂明 / 苏璟静 ====================

    [Fact]
    public void XieYouHanCastsRoundSquareOnOddAndPurityBlastOnEven()
    {
        var session = NewActionSession(7, 4);
        var w = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.W, w.Slot);

        Play(session, new SkipAction());
        GotoRound(session, 2);
        var me = session.PlayerA.Current!;
        var q = me.GetSkill(SkillSlot.Q)!;
        q.SetState("purity", 4);
        q.Definition = q.Definition with { Mp = 4 };
        me.Stats.AddMp(10);

        var c = Assert.IsType<CastSkillAction>(First(session));
        Assert.Equal(SkillSlot.Q, c.Slot);
    }

    [Fact]
    public void ZhangKeXiFollowsQThenWThenTideChoiceOpening()
    {
        var session = NewActionSession(8, 4);
        var q = FirstCast(session, SkillSlot.Q); // 第 1 回合 Q
        Play(session, q);
        GotoRound(session, 2);
        var w = FirstCast(session, SkillSlot.W); // 第 2 回合 W
        Play(session, w);
        GotoRound(session, 3);
        FirstCast(session, SkillSlot.E);         // 第 3 回合起 E 汐之抉择
    }

    private static CastSkillAction FirstCast(BattleSession session, SkillSlot slot)
    {
        var action = First(session);
        var cast = Assert.IsType<CastSkillAction>(action);
        Assert.Equal(slot, cast.Slot);
        return cast;
    }

    [Fact]
    public void ZhengXinYuMeteorOnOddAndFlowerAfterManaGear()
    {
        var session = NewActionSession(9, 4);
        Assert.Equal(SkillSlot.W, Assert.IsType<CastSkillAction>(First(session)).Slot); // 单数必放流星
        Assert.Equal(2, AiBrain.ChooseCrystalBranch(session, BattleSide.A));            // 分支2：流星 +8

        Play(session, new SkipAction());
        GotoRound(session, 2);
        var me = session.PlayerA.Current!;
        Assert.IsType<BasicAttackAction>(First(session)); // 无回蓝装：双数回合不满血普攻
        me.Stats.AddMpRegen(2); // 回蓝装成形（总回蓝 ≥6）
        me.Stats.AddMp(20);
        Assert.Equal(SkillSlot.E, Assert.IsType<CastSkillAction>(First(session)).Slot); // 予恋之花
    }

    [Fact]
    public void LiuKeMingMoonlightWhenHealthyAndSwordDanceWithHighAttack()
    {
        // 敌方满血：月光剑（45% 最大生命）优于剑舞
        var s1 = NewActionSession(10, 4, seed: 21);
        Assert.Equal(SkillSlot.W, Assert.IsType<CastSkillAction>(First(s1)).Slot);

        // 护甲低且自身攻击高（+6 攻到 13）：剑舞两连普攻收益更高
        var s2 = NewActionSession(10, 4, seed: 22);
        s2.PlayerA.Current!.Stats.AddAttack(6);
        Assert.Equal(SkillSlot.Q, Assert.IsType<CastSkillAction>(First(s2)).Slot);
    }

    [Fact]
    public void SuJingJingPlaysPrincessOrderLightSwordRiftThenBasic()
    {
        var session = NewActionSession(11, 4);
        Assert.Equal(SkillSlot.R, Assert.IsType<CastSkillAction>(First(session)).Slot); // R 公主号令起手
        Assert.Equal(2, AiBrain.ChooseCrystalBranch(session, BattleSide.A));            // 分支2：基础攻击 +4

        Play(session, new CastSkillAction(SkillSlot.R));
        GotoRound(session, 2);
        Assert.Equal(SkillSlot.E, Assert.IsType<CastSkillAction>(First(session)).Slot); // E 光炽剑

        Play(session, new CastSkillAction(SkillSlot.E));
        GotoRound(session, 3);
        Assert.Equal(SkillSlot.W, Assert.IsType<CastSkillAction>(First(session)).Slot); // W 裂缝

        Play(session, new CastSkillAction(SkillSlot.W));
        GotoRound(session, 4);
        Assert.IsType<BasicAttackAction>(First(session)); // 光炽剑+裂缝增攻 → 接普攻
    }

    [Fact]
    public void VictoriaKeepsAnthemUpThenBasicAttacks()
    {
        var session = NewActionSession(12, 4);
        Assert.Equal(SkillSlot.W, Assert.IsType<CastSkillAction>(First(session)).Slot); // 圣歌起手
        Play(session, new CastSkillAction(SkillSlot.W));
        GotoRound(session, 2);
        Assert.IsType<BasicAttackAction>(First(session)); // 圣歌持续中一直普攻
    }
}
