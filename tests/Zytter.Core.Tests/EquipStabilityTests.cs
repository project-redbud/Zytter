using Zytter.Core.Ai;
using Zytter.Core.Battle;
using Zytter.Core.Common;
using Zytter.Core.Data;

namespace Zytter.Core.Tests;

/// <summary>
/// 自动换装稳定性回归：装备排序/换装决策不得因自身换装改变评估结果而反复互穿
/// （实机日志曾出现 AI 每 tick 在【鹰角弓】↔【圣月斗篷】间无限替换）。
/// </summary>
public class EquipStabilityTests
{
    private static List<int> RunEquipToConvergence(BattleSession session, BattleSide side, int maxSteps = 8)
    {
        var seq = new List<int>();
        while (seq.Count < maxSteps)
        {
            var decision = AiBrain.ChooseEquip(session, side);
            if (decision is null) return seq;
            seq.Add(decision.Value.ItemId);
            session.Execute(new EquipCommand(side, decision.Value.Slot, decision.Value.ItemId));
        }
        Assert.Fail($"换装未在 {maxSteps} 步内收敛：{string.Join(",", seq)}");
        return seq;
    }

    [Fact]
    public void MageThreatDefenseChoiceDoesNotOscillateAcrossHp()
    {
        // 复现实机日志场景：刘珂明穿 二阶红月+鹰角弓，背包有圣月斗篷/坚韧者之盾/大回复药，
        // 面对带紫月+二阶红月的奕阳；遍历全部血量区间都必须在 2 次内收敛且不再来回替换。
        ulong seed = 100;
        for (int hp = 1; hp <= 38; hp++)
        {
            seed++;
            var session = BattleTestHelper.CreateSession(seed, rosterA: new[] { 1 }, rosterB: new[] { 10 });
            BattleTestHelper.EnterActionPhase(session, 10);
            var a = session.PlayerA.Current!;
            var b = session.PlayerB.Current!;
            a.Equipment.Wear(EquipmentSlot.Z, 13);
            a.Equipment.Wear(EquipmentSlot.X, 27);
            b.Equipment.Wear(EquipmentSlot.Z, 27);
            b.Equipment.Wear(EquipmentSlot.X, 16);
            session.PlayerB.Box.Add(21);
            session.PlayerB.Box.Add(22);
            session.PlayerB.Box.Add(4);
            b.Stats.AddHp(-(b.Stats.Hp - hp));

            var seq = RunEquipToConvergence(session, BattleSide.B, maxSteps: 6);
            Assert.True(seq.Count <= 2, $"hp={hp} 换装步数异常：{string.Join(",", seq)}");
            Assert.Null(AiBrain.ChooseEquip(session, BattleSide.B));
            Assert.Equal(27, b.Equipment.GetWorn(EquipmentSlot.Z)); // 二阶红月始终保留在 Z 槽
        }
    }

    [Fact]
    public void PhysicalSwordUpgradeDoesNotPingPong()
    {
        // 物理系买得起长剑时用长剑替换鹰角弓/猎杀者匕首，替换后不得再换回
        var session = BattleTestHelper.CreateSession(seed: 7, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 2);
        var b = session.PlayerB.Current!;
        b.Equipment.Wear(EquipmentSlot.Z, 27);
        b.Equipment.Wear(EquipmentSlot.X, 16);
        session.PlayerB.Box.Add(15); // 长剑-朝醉青烟

        var seq = RunEquipToConvergence(session, BattleSide.B, maxSteps: 6);
        Assert.Single(seq);
        Assert.Equal(15, seq[0]);
        Assert.Equal(15, b.Equipment.GetWorn(EquipmentSlot.X));
        Assert.Contains(16, session.PlayerB.Box.Items);
        Assert.Null(AiBrain.ChooseEquip(session, BattleSide.B));
    }

    [Fact]
    public void BaseAndSecondTierRedMoonDoNotReplaceEachOther()
    {
        // 同时拥有二阶与一阶红月时（Rank 同为最高）不得按 id 平局来回互穿
        var session = BattleTestHelper.CreateSession(seed: 9, rosterA: new[] { 4 }, rosterB: new[] { 5 });
        BattleTestHelper.EnterActionPhase(session, 2);
        var b = session.PlayerB.Current!;
        b.Equipment.Wear(EquipmentSlot.Z, 27);
        session.PlayerB.Box.Add(14);
        session.PlayerB.Box.Add(16);

        var seq = RunEquipToConvergence(session, BattleSide.B, maxSteps: 6);
        Assert.True(seq.Count <= 2, $"换装步数异常：{string.Join(",", seq)}");
        Assert.Equal(27, b.Equipment.GetWorn(EquipmentSlot.Z));
        Assert.Contains(14, session.PlayerB.Box.Items);
        Assert.Null(AiBrain.ChooseEquip(session, BattleSide.B));
    }

    [Fact]
    public void AiDriverEquipmentChangesStayBoundedPerRound()
    {
        // 驱动层护栏：即使反复 Tick 同一行动阶段，单回合每英雄最多 2 次装备变更
        var session = BattleTestHelper.CreateSession(seed: 8, rosterA: new[] { 1 }, rosterB: new[] { 10 });
        BattleTestHelper.EnterActionPhase(session, 10);
        var a = session.PlayerA.Current!;
        var b = session.PlayerB.Current!;
        a.Equipment.Wear(EquipmentSlot.Z, 13);
        a.Equipment.Wear(EquipmentSlot.X, 27);
        b.Equipment.Wear(EquipmentSlot.Z, 27);
        b.Equipment.Wear(EquipmentSlot.X, 16);
        session.PlayerB.Box.Add(21);
        session.PlayerB.Box.Add(22);
        b.Stats.AddHp(-(b.Stats.Hp - 5));

        var driver = new AiDriver();
        var roomId = Guid.NewGuid();
        int before = session.Log.OfType<EquipmentChangedEvent>().Count();
        for (int i = 0; i < 30; i++)
            driver.TickBattle(session, BattleSide.B, roomId);

        int changes = session.Log.OfType<EquipmentChangedEvent>().Count() - before;
        Assert.InRange(changes, 0, 2);
        Assert.Null(AiBrain.ChooseEquip(session, BattleSide.B));
    }

    [Fact]
    public void FullAiBattlesNeverPingPongEquipment()
    {
        // 整场 AI 对局回归（复现实机：罗天杰回合在鹰角弓↔圣月斗篷间无限替换）：
        // 同一回合同一方同一槽位的装备变更次数必须有限，且不存在交替互穿。
        var catalog = GameDataCatalog.LoadDefault();
        (int[] A, int[] B)[] lineups =
        {
            (new[] { 1, 11, 7 }, new[] { 4, 8, 9 }),
            (new[] { 4, 12, 5 }, new[] { 10, 1, 2 }),
            (new[] { 10, 6, 3 }, new[] { 8, 9, 7 }),
            (new[] { 8, 2, 12 }, new[] { 4, 10, 11 }),
        };

        for (int i = 0; i < lineups.Length; i++)
        {
            ulong seed = (ulong)(i + 1);
            var (rosterA, rosterB) = lineups[i];
            var roomId = Guid.NewGuid();
            var session = new BattleSession(
                catalog, new BattleConfig(), new SeededRng(seed),
                rosterA.Select(catalog.GetHero).ToList(),
                rosterB.Select(catalog.GetHero).ToList());
            var dA = new AiDriver { Rng = new Random((int)(seed * 7919 + 11)) };
            var dB = new AiDriver { Rng = new Random((int)(seed * 104729 + 22)) };
            session.Start();
            int guard = 0;
            while (!session.IsFinished && guard++ < 5_000_000)
            {
                dA.TickBattle(session, BattleSide.A, roomId);
                dB.TickBattle(session, BattleSide.B, roomId);
                if (!session.IsFinished) session.Tick(0.25);
            }
            Assert.True(session.IsFinished, $"seed={seed} 对局未结束");

            int round = 0;
            var perSlot = new Dictionary<(int Round, BattleSide Side, string Slot), int>();
            foreach (var e in session.Log)
            {
                if (e is RoundStartedEvent rs) round = rs.Round;
                if (e is EquipmentChangedEvent eq)
                {
                    var key = (round, eq.Side, eq.Slot);
                    perSlot[key] = perSlot.GetValueOrDefault(key) + 1;
                }
            }
            Assert.True(perSlot.Count > 0, $"seed={seed} 整局没有任何换装事件，测试无覆盖力");
            foreach (var (key, count) in perSlot)
            {
                Assert.True(count <= 4,
                    $"seed={seed} 第{key.Round}回合 {key.Side} 方 {key.Slot} 槽装备变更 {count} 次（疑似互穿死循环）");
            }
        }
    }
}
