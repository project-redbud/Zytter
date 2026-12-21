using Zytter.Core.Battle;
using Zytter.Core.Buffs;
using Zytter.Core.Common;
using Zytter.Core.Rules;
using Zytter.Core.Skills;

namespace Zytter.Core.Tests;

public class DamageFormulaTests
{
    private static BattleSession Session(ulong seed = 42) => BattleTestHelper.CreateSession(seed);

    [Fact]
    public void BasicAttackUsesLinearArmorReduction()
    {
        // 奕阳 atk6 vs 罗天杰 def1：d = 6 - round(1*(1-0)) = 5
        var session = Session();
        var attacker = session.PlayerA.Current!;
        var defender = session.PlayerB.Current!;
        int hpBefore = defender.Stats.Hp;

        var result = DamageCalculator.BasicAttack(session, attacker, defender);

        Assert.False(result.Dodged);
        Assert.Equal(5, result.FinalDamage);
        Assert.Equal(hpBefore - 5, defender.Stats.Hp);
    }

    [Fact]
    public void BasicAttackDamageNeverNegative()
    {
        // 张可汐 atk3 vs 张枫 def3：d = 3 - 3 = 0
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 8 }, rosterB: new[] { 5 });
        var attacker = session.PlayerA.Current!;
        var defender = session.PlayerB.Current!;

        var result = DamageCalculator.BasicAttack(session, attacker, defender);
        Assert.Equal(0, result.FinalDamage);
    }

    [Fact]
    public void ArmorPenetrationReducesEffectiveArmor()
    {
        // 长剑 30% 物穿：d = 6 - round(1 * 0.7) = 6
        var session = Session();
        var attacker = session.PlayerA.Current!;
        var defender = session.PlayerB.Current!;
        attacker.Equipment.Consumed.Add(15); // 长剑-朝醉青烟 atk+5 adp+0.3

        var result = DamageCalculator.BasicAttack(session, attacker, defender);
        // atk 6+5=11, def 1*(1-0.3)=0.7→1, d = 11-1 = 10
        Assert.Equal(10, result.FinalDamage);
    }

    [Fact]
    public void MagicDamageUsesMagicDefenseReduction()
    {
        // 郈与却 W 强力剥削目标魔抗：先入为主 +30% 魔穿后 7 - round(3*(0.7)) = 7-2 = 5
        var session = Session();
        var attacker = session.PlayerA.Current!;   // 奕阳 app 0
        var defender = session.PlayerB.Current!;   // 罗天杰 adf 3

        int d = DamageCalculator.ComputeMagicDamage(session, attacker, defender, 7);
        Assert.Equal(4, d); // 7 - round(3*1) = 4
    }

    [Fact]
    public void MagicPenetrationFromBuffApplies()
    {
        var session = Session();
        var attacker = session.PlayerA.Current!;
        var defender = session.PlayerB.Current!;

        var def = session.Catalog.GetBuff("first_move");
        session.ApplyBuff(attacker, def, 1, 3);

        // app 0.3 → 7 - round(3*0.7) = 7-2 = 5
        int d = DamageCalculator.ComputeMagicDamage(session, attacker, defender, 7);
        Assert.Equal(5, d);
    }

    [Fact]
    public void TrueDamageIgnoresEverything()
    {
        var session = Session();
        var defender = session.PlayerB.Current!;
        int hpBefore = defender.Stats.Hp;

        DamageCalculator.True(session, defender, 9);
        Assert.Equal(hpBefore - 9, defender.Stats.Hp);
    }

    [Fact]
    public void IceWingsAbsorbPhysicalDamageAndBreakAt20()
    {
        var session = Session();
        var defender = session.PlayerB.Current!; // 罗天杰
        session.ApplyBuff(defender, session.Catalog.GetBuff("ice_wings"), 1, 3);

        int hpBefore = defender.Stats.Hp;
        // 奕阳 atk6 vs def1 → 每击 5 点，全被羽翼吸收
        for (int i = 0; i < 4; i++)
            DamageCalculator.BasicAttack(session, session.PlayerA.Current!, defender);

        Assert.Equal(hpBefore, defender.Stats.Hp); // 无实际伤害
        Assert.False(defender.Buffs.Has("ice_wings")); // 累计 20 → 破碎
    }

    [Fact]
    public void HourglassAbsorbsAllDamage()
    {
        var session = Session();
        var defender = session.PlayerB.Current!;
        defender.State["hourglass_rounds"] = 4;
        session.ApplyBuff(defender, session.Catalog.GetBuff("hourglass"), 1, -1);

        int hpBefore = defender.Stats.Hp;
        DamageCalculator.BasicAttack(session, session.PlayerA.Current!, defender);
        Assert.Equal(hpBefore, defender.Stats.Hp);
        Assert.Equal(5, session.PlayerB.Current!.Buffs.Get("hourglass")!.V1);
    }

    [Fact]
    public void GuardsBlockUpToFourPerHit()
    {
        // 苏璟静有 R 技能（公主号令）
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 1 }, rosterB: new[] { 11 });
        var defender = session.PlayerB.Current!;
        defender.GetSkill(Data.SkillSlot.R)!.SetState("guards", 1);
        session.ApplyBuff(defender, session.Catalog.GetBuff("princess_order"), 1, -1);

        int hpBefore = defender.Stats.Hp;
        DamageCalculator.BasicAttack(session, session.PlayerA.Current!, defender);
        // 奕阳 atk6 vs 苏璟静 def2 → 4 点全被禁卫军抵挡
        Assert.Equal(hpBefore, defender.Stats.Hp);
        Assert.Equal(0, defender.GetSkill(Data.SkillSlot.R)!.GetState("guards"));
    }
}

public class VictoryJudgeTests
{
    [Fact]
    public void RoundExhaustionPrefersMoreRemainingHeroes()
    {
        var session = BattleTestHelper.CreateSession();
        // B 方已死 1 名英雄（换人后 RosterIndex=1）
        session.PlayerB.RosterIndex = 1;

        var winner = VictoryJudge.JudgeByRoundExhaustion(session.PlayerA, session.PlayerB);
        Assert.Equal(BattleSide.A, winner);
    }

    [Fact]
    public void RoundExhaustionPrefersHigherHpPercent()
    {
        var session = BattleTestHelper.CreateSession();
        session.PlayerA.Current!.Stats.AddHp(-10); // 31→21, 67.7%
        session.PlayerB.Current!.Stats.AddHp(-15); // 33→18, 54.5%

        var winner = VictoryJudge.JudgeByRoundExhaustion(session.PlayerA, session.PlayerB);
        Assert.Equal(BattleSide.A, winner);
    }

    [Fact]
    public void RoundExhaustionTieGoesToRoomOwner()
    {
        // 同英雄同血量 → 数量/百分比/具体值全平 → 房主胜
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 1 }, rosterB: new[] { 1 });
        var winner = VictoryJudge.JudgeByRoundExhaustion(session.PlayerA, session.PlayerB);
        Assert.Equal(BattleSide.A, winner);
    }

    [Fact]
    public void HpPercentComparisonUsesFloatingPoint()
    {
        // 修复原版整数除法缺陷：10/20 (50%) vs 1/3 (33%) 必须正确比较
        var session = BattleTestHelper.CreateSession();
        session.PlayerA.Current!.Stats.AddHp(-21); // 31→10
        session.PlayerB.Current!.Stats.AddHp(-32); // 33→1

        var winner = VictoryJudge.JudgeByRoundExhaustion(session.PlayerA, session.PlayerB);
        Assert.Equal(BattleSide.A, winner); // 10/31 > 1/33
    }
}

public class SkillBehaviorTests
{
    [Fact]
    public void BurningAppliesStacksAndTicksDamage()
    {
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var yy = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        // 结晶2 100% 命中：直接施加灼烧
        yy.CrystalActive = true;
        yy.CrystalBranch = 2;

        session.Execute(new SubmitActionCommand(BattleSide.A, new CastSkillAction(Data.SkillSlot.Q)));
        session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(session, 5.01);

        // 原版：灼烧在施放当回合的结算末就 tick 一次（3 → 2）
        Assert.Equal(2, target.State.GetValueOrDefault("burn_stacks"));
        Assert.True(target.Buffs.Has("burn"));
    }

    [Fact]
    public void BurningDamageCreditsCasterAndTeamStatistics()
    {
        // A=奕阳 mp18/adf… B=罗天杰 魔抗 3：烈日之箭不直接伤害，灼烧每跳 5-3=2 点
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var yy = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        yy.CrystalActive = true;
        yy.CrystalBranch = 2;
        int targetHpBefore = target.Stats.Hp;

        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new SkipAction());

        int expectedTick = 2; // 5 魔伤 - 罗天杰 3 魔抗
        Assert.Equal(targetHpBefore - expectedTick, target.Stats.Hp);
        Assert.Equal(2, target.State.GetValueOrDefault("burn_stacks"));
        Assert.Equal(expectedTick, yy.DamageDealt);
        Assert.Equal(expectedTick, session.PlayerA.TotalDamageDealt);
        Assert.Equal(expectedTick, session.PlayerB.TotalDamageTaken);
        Assert.Contains(session.Log, e => e is DamageDealtEvent { TargetSide: BattleSide.B, Amount: 2, Type: DamageType.Magical });
    }

    [Fact]
    public void BurnTickTriggersCasterZiyueInsteadOfVictim()
    {
        // A=奕阳（佩戴紫月神杖），B=张可汐（adf 0，也佩戴紫月神杖作对照）
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1 }, rosterB: new[] { 8 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var yy = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        yy.Equipment.Wear(EquipmentSlot.Z, 13);       // 施法者紫月神杖
        target.Equipment.Wear(EquipmentSlot.Z, 13);   // 受害者也有紫月：不应被灼烧触发反打奕阳
        yy.CrystalActive = true;
        yy.CrystalBranch = 2; // 烈日之箭 100% 命中
        int yyHpBefore = yy.Stats.Hp;
        int targetHpBefore = target.Stats.Hp;

        // 第 1 回合：灼烧 5（张可汐 adf 0）+ 回合末灼烧触发奕阳紫月 4 = 9 点打向对方
        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new SkipAction());
        Assert.Equal(targetHpBefore - 9, target.Stats.Hp);
        Assert.Equal(yyHpBefore, yy.Stats.Hp);
        Assert.DoesNotContain(session.Log, e => e is DamageDealtEvent { TargetSide: BattleSide.A });

        // 第 2 回合：灼烧 5 + 上回合紫月第 2 跳 4 + 本回合灼烧再触发的同回合紫月 4 = 13，全打向对方
        BattleTestHelper.EnterActionPhase(session, 2);
        int logBefore = session.Log.Count;
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        var r2Hits = session.Log.Skip(logBefore).OfType<DamageDealtEvent>()
            .Where(e => e.TargetSide == BattleSide.B).Select(e => e.Amount).OrderBy(x => x).ToList();
        Assert.Equal(new[] { 4, 4, 5 }, r2Hits);
        Assert.DoesNotContain(session.Log.Skip(logBefore), e => e is DamageDealtEvent { TargetSide: BattleSide.A });
        Assert.Equal(yyHpBefore, yy.Stats.Hp);
    }

    [Fact]
    public void BurnCasterDeathCancelsZiyuePassiveAndPending()
    {
        // A=奕阳→郈与却，B=张可汐→罗天杰
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 1, 6 }, rosterB: new[] { 8, 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var yy = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        yy.Equipment.Wear(EquipmentSlot.Z, 13); // 紫月神杖
        yy.CrystalActive = true;
        yy.CrystalBranch = 2;

        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new SkipAction());
        // 第 1 回合：灼烧 5 + 紫月 4 = 9；并排入紫月第 2 跳
        Assert.Equal(27 - 9, target.Stats.Hp);

        // 奕阳阵亡（R2 结算后换下）→ 灼烧跳不再触发其紫月，已排队的紫月第 2 跳也取消
        yy.Stats.AddHp(-yy.Stats.Hp);
        BattleTestHelper.EnterActionPhase(session, 2);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.NotEqual(yy.Id, session.PlayerA.Current!.Id); // 已换上郈与却
        Assert.Equal(27 - 9, target.Stats.Hp); // 本回合无灼烧伤害（原施法者已阵亡）也无紫月追加

        // 第 3 回合：灼烧基础伤害（新当前英雄魔穿/加成）继续结算，但不会触发任何紫月
        int logBefore = session.Log.Count;
        BattleTestHelper.EnterActionPhase(session, 3);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        var hits = session.Log.Skip(logBefore).OfType<DamageDealtEvent>()
            .Where(e => e.TargetSide == BattleSide.B).ToList();
        Assert.NotEmpty(hits);
        Assert.DoesNotContain(hits, e => e.Amount == 4); // 没有紫月 4 点追加
        Assert.All(hits, e => Assert.Equal(5, e.Amount)); // 只有灼烧基础 5 点（张可汐 adf 0）
        Assert.DoesNotContain(session.Log, e => e is DamageDealtEvent { TargetSide: BattleSide.A });
    }

    [Fact]
    public void BoneBreakerSelfDamageAndTargetFloor()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 4 }, rosterB: new[] { 1 });
        var ltj = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;

        // 上场 ≥2 回合
        ltj.HeroTime = 2;
        // 把目标打到 1 血
        target.Stats.AddHp(-(target.Stats.Hp - 1));

        var effect = session.SkillEffects.Get("ltj_e");
        var ctx = new SkillCastContext
        {
            Session = session,
            Caster = ltj,
            Target = target,
            Slot = Data.SkillSlot.E,
            Runtime = ltj.GetSkill(Data.SkillSlot.E)!,
        };
        effect.Validate(ctx);
        ltj.Stats.AddMp(-ctx.Runtime.Definition.Mp);
        effect.Execute(ctx);

        Assert.Equal(ltj.Stats.Hp, ltj.Stats.MaxHp - 7); // 自损 7
        Assert.Equal(2, target.Stats.Hp); // 生命保底 2
    }

    [Fact]
    public void MeteorRespectsOddRoundOnly()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 9 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 2); // 第 2 回合（双数）

        var zxy = session.PlayerA.Current!;
        var effect = session.SkillEffects.Get("zxy_w");
        var ctx = new SkillCastContext
        {
            Session = session,
            Caster = zxy,
            Target = session.PlayerB.Current,
            Slot = Data.SkillSlot.W,
            Runtime = zxy.GetSkill(Data.SkillSlot.W)!,
        };
        Assert.Throws<RuleViolationException>(() => effect.Validate(ctx));
    }

    [Fact]
    public void PraiseBurnsEnemyMpOnNextMagicDamage()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 9 }, rosterB: new[] { 4 });
        var zxy = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;

        zxy.GetSkill(Data.SkillSlot.Q)!.SetState("praise_active", 1);
        session.ApplyBuff(zxy, session.Catalog.GetBuff("praise"), 1, -1);

        int mpBefore = target.Stats.Mp;
        DamageCalculator.Magic(session, zxy, target, 10, false);

        int expectedBurn = (int)Math.Round(target.Stats.MaxMp * 0.42);
        Assert.Equal(Math.Max(0, mpBefore - expectedBurn), target.Stats.Mp);
        Assert.Equal(0, zxy.GetSkill(Data.SkillSlot.Q)!.GetState("praise_active"));
    }

    [Fact]
    public void LiberationStacksGiveAttackAndDefense()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 2 }, rosterB: new[] { 4 });
        var lxs = session.PlayerA.Current!;

        var effect = session.SkillEffects.Get("lxs_w");
        var ctx = new SkillCastContext
        {
            Session = session,
            Caster = lxs,
            Target = null,
            Slot = Data.SkillSlot.W,
            Runtime = lxs.GetSkill(Data.SkillSlot.W)!,
        };
        lxs.Stats.AddMp(-ctx.Runtime.Definition.Mp);
        effect.Execute(ctx);
        effect.Execute(ctx);

        Assert.Equal(2, lxs.Buffs.Get("liberation")!.Stacks);
        Assert.Equal(10, StatsResolver.Attack(session, lxs));  // 6 + 2*2
        Assert.Equal(5, StatsResolver.Defense(session, lxs));  // 3 + 1*2
    }

    [Fact]
    public void DemonicRageKillsInstantlyAndRefillsMp()
    {
        var session = BattleTestHelper.CreateSession(seed: 1, rosterA: new[] { 2 }, rosterB: new[] { 4 });
        var lxs = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;

        // 强制成功：kill_chance = 100（100 数字判定）→ 必杀
        lxs.GetSkill(Data.SkillSlot.E)!.SetState("kill_chance", 100);
        lxs.Stats.AddMp(-3); // 消耗部分魔法

        var effect = session.SkillEffects.Get("lxs_e");
        var ctx = new SkillCastContext
        {
            Session = session,
            Caster = lxs,
            Target = target,
            Slot = Data.SkillSlot.E,
            Runtime = lxs.GetSkill(Data.SkillSlot.E)!,
        };
        effect.Execute(ctx);

        Assert.True(target.IsDead);
        Assert.Equal(lxs.Stats.MaxMp, lxs.Stats.Mp); // 回满蓝
        Assert.Equal(10, lxs.GetSkill(Data.SkillSlot.E)!.GetState("kill_chance")); // 秒杀成功重置回 10%
    }

    [Fact]
    public void DemonicRageUsesPercentRollAndGrowsFivePerUse()
    {
        // 基础 10%：掷 0~99 的 100 数字判定；失败 +5%，成功重置 10%
        bool foundFailure = false;
        for (ulong seed = 1; seed <= 30 && !foundFailure; seed++)
        {
            var session = BattleTestHelper.CreateSession(seed: seed, rosterA: new[] { 2 }, rosterB: new[] { 4 });
            var lxs = session.PlayerA.Current!;
            var target = session.PlayerB.Current!;
            var runtime = lxs.GetSkill(Data.SkillSlot.E)!;
            Assert.Equal(10, runtime.GetState("kill_chance", LiuXiaoShiEEffect.InitialChance));

            var effect = session.SkillEffects.Get("lxs_e");
            var ctx = new SkillCastContext
            {
                Session = session,
                Caster = lxs,
                Target = target,
                Slot = Data.SkillSlot.E,
                Runtime = runtime,
            };
            effect.Execute(ctx);

            var roll = session.Log.OfType<LuckRollEvent>().Last(e => e.SkillName == "魔王怒");
            Assert.Equal(100, roll.Sides);
            Assert.Equal(10, roll.Threshold);
            Assert.InRange(roll.Rolled, 0, 99);

            if (!target.IsDead)
            {
                Assert.False(roll.Success);
                Assert.Equal(15, runtime.GetState("kill_chance")); // 失败一次 +5%
                foundFailure = true;
            }
            else
            {
                Assert.True(roll.Success);
                Assert.Equal(10, runtime.GetState("kill_chance")); // 成功重置 10%
            }
        }
        Assert.True(foundFailure, "至少应命中一次未秒杀分支");
    }

    [Fact]
    public void OracleViolationLosesTwoDefensePermanently()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 12 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var w = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        target.State["oracle_rule"] = 1; // 必须普攻
        session.ApplyBuff(target, session.Catalog.GetBuff("oracle"), 1, -1);

        int defBefore = target.Stats.Defense;
        session.Execute(new SubmitActionCommand(BattleSide.B, new CastSkillAction(Data.SkillSlot.W)));
        Assert.Equal(defBefore - 2, target.Stats.Defense);
    }

    [Fact]
    public void StarRushStealsArmorForNextRoundOnly()
    {
        // A=杨圣诺(def2) B=张枫(def3)：新星冲刺偷 3 点护甲，只在「下个回合」生效
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 3 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var ysn = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        int casterDef = ysn.Stats.Defense;
        int targetDef = target.Stats.Defense;

        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 2);

        // 第 2 回合行动阶段：偷甲生效
        Assert.Equal(casterDef + 3, ysn.Stats.Defense);
        Assert.Equal(targetDef - 3, target.Stats.Defense);
        Assert.True(ysn.Buffs.Has("star_rush_steal"));
        Assert.True(target.Buffs.Has("star_rush_stolen"));

        // 第 2 回合结束（第 3 回合）：归还护甲并移除 Buff，不会永久持续
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 3);
        Assert.Equal(casterDef, ysn.Stats.Defense);
        Assert.Equal(targetDef, target.Stats.Defense);
        Assert.False(ysn.Buffs.Has("star_rush_steal"));
        Assert.False(target.Buffs.Has("star_rush_stolen"));
    }

    [Fact]
    public void StarRushCancelsWhenCasterDiesBeforeSteal()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 3, 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var ysn = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        int targetDef = target.Stats.Defense;

        // 杨圣诺 1 血先手 Q（伤害 7 秒不掉张枫），随后被张枫普攻击杀；换人后新英雄不应被偷甲/扣甲
        ysn.Stats.AddHp(-(ysn.Stats.Hp - 1));
        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new BasicAttackAction());
        BattleTestHelper.EnterActionPhase(session, 3);

        var next = session.PlayerA.Current!;
        Assert.Equal("罗天杰", next.Hero.Name);
        Assert.Equal(1, next.Stats.Defense);
        Assert.False(next.Buffs.Has("star_rush_steal"));
        Assert.Equal(targetDef, target.Stats.Defense);
        Assert.False(target.Buffs.Has("star_rush_stolen"));
    }

    [Fact]
    public void StarRushRestoreSkipsSwitchedVictimAndStillRestoresCaster()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 3 }, rosterB: new[] { 5, 4 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var ysn = session.PlayerA.Current!;
        var target = session.PlayerB.Current!;
        int casterDef = ysn.Stats.Defense;
        int targetDef = target.Stats.Defense;

        BattleTestHelper.PlayRound(session, new CastSkillAction(Data.SkillSlot.Q), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 2);
        Assert.Equal(casterDef + 3, ysn.Stats.Defense);

        // 第 2 回合目标被击杀：归还时不得把 +3 加给新上场的英雄，但施法者的护甲必须正常归还
        target.Stats.AddHp(-(target.Stats.Hp - 1));
        BattleTestHelper.PlayRound(session, new BasicAttackAction(), new SkipAction());
        BattleTestHelper.EnterActionPhase(session, 3);

        Assert.Equal("罗天杰", session.PlayerB.Current!.Hero.Name);
        Assert.Equal(1, session.PlayerB.Current!.Stats.Defense);
        Assert.False(session.PlayerB.Current!.Buffs.Has("star_rush_stolen"));
        Assert.Equal(casterDef, ysn.Stats.Defense);
        Assert.False(ysn.Buffs.Has("star_rush_steal"));
    }

    [Fact]
    public void YiYangSkillsEmitLuckRollEvents()
    {
        var session = BattleTestHelper.CreateSession(seed: 5, rosterA: new[] { 1 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        // 释放暗影之刺（W：幸运数字判定）
        session.Execute(new SubmitActionCommand(BattleSide.A, new CastSkillAction(Data.SkillSlot.W)));
        session.Execute(new SubmitActionCommand(BattleSide.B, new SkipAction()));
        BattleTestHelper.Tick(session, 5.01);

        Assert.Contains(session.Log, e => e is LuckRollEvent { SkillName: "暗影之刺" });
        var roll = session.Log.OfType<LuckRollEvent>().First(e => e.SkillName == "暗影之刺");
        Assert.InRange(roll.Rolled, 0, 9);
    }

    [Fact]
    public void OracleViolationEmitsResultInfo()
    {
        var session = BattleTestHelper.CreateSession(rosterA: new[] { 12 }, rosterB: new[] { 4 });
        BattleTestHelper.EnterActionPhase(session, 1);

        var target = session.PlayerB.Current!;
        target.State["oracle_rule"] = 1; // 必须普攻
        session.ApplyBuff(target, session.Catalog.GetBuff("oracle"), 1, -1);

        session.Execute(new SubmitActionCommand(BattleSide.B, new CastSkillAction(Data.SkillSlot.W)));

        Assert.Contains(session.Log, e => e is SkillInfoEvent { Key: "oracle_result", Value: 1 });
    }
}

/// <summary>结晶之力激活条件回归：设定为「上场 5 回合 或 累计造成 20 点魔法伤害」。</summary>
public class CrystalActivationTests
{
    [Fact]
    public void CrystalActivatesAfterFiveRounds()
    {
        var session = BattleTestHelper.CreateSession(seed: 21, rosterA: new[] { 6 }, rosterB: new[] { 4 });
        for (int round = 1; round <= 4; round++)
        {
            BattleTestHelper.EnterActionPhase(session, round);
            BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        }
        Assert.Contains(session.Log, e => e is RoundEndedEvent { Round: 4 });
        Assert.DoesNotContain(session.Log, e => e is CrystalReadyEvent { Side: BattleSide.A });

        BattleTestHelper.EnterActionPhase(session, 5);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Contains(session.Log, e => e is CrystalReadyEvent { Side: BattleSide.A });
    }

    [Fact]
    public void CrystalDamageConditionCountsOnlyMagicDamage()
    {
        var session = BattleTestHelper.CreateSession(seed: 22, rosterA: new[] { 6 }, rosterB: new[] { 3 });
        BattleTestHelper.EnterActionPhase(session, 1);
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;

        // 物理伤害只累计总伤害，不计入魔法伤害
        DamageCalculator.BasicAttack(session, a, b);
        Assert.True(a.DamageDealt > 0);
        Assert.Equal(0, a.MagicDamageDealt);

        // 总伤害远超 20 但魔法伤害为 0：不会激活
        a.DamageDealt = 50;
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.DoesNotContain(session.Log, e => e is CrystalReadyEvent { Side: BattleSide.A });

        // 累计 20 点魔法伤害 → 下一回合结算后激活
        DamageCalculator.Magic(session, a, b, 20, isEquipmentPassive: true, source: "test");
        Assert.Equal(20, a.MagicDamageDealt);
        BattleTestHelper.EnterActionPhase(session, 2);
        BattleTestHelper.PlayRound(session, new SkipAction(), new SkipAction());
        Assert.Contains(session.Log, e => e is CrystalReadyEvent { Side: BattleSide.A });
    }
}
