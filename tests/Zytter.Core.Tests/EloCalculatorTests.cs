using Zytter.Core.Battle;

namespace Zytter.Core.Tests;

/// <summary>旧版 Fight.getElo() ELO/Rating 结算公式移植验证。</summary>
public class EloCalculatorTests
{
    [Fact]
    public void RatingIsDamageOverTakenWithHighRatingCap()
    {
        Assert.Equal(2.0, EloCalculator.ComputeRating(20, 10));
        // Rating 是伤害/承伤比值，本来就可以是 0.几
        Assert.Equal(0.5, EloCalculator.ComputeRating(5, 10));
        Assert.Equal(0.33, EloCalculator.ComputeRating(1, 3));
        // 累计伤害为 0（如开局掉线）时按原版 damage<=0 → 1，再除以承伤
        Assert.Equal(0.1, EloCalculator.ComputeRating(0, 10));
        Assert.Equal(1.0, EloCalculator.ComputeRating(0, 0)); // 不足 1 按 1 处理 → 1/1
        Assert.Equal(2.80, EloCalculator.ComputeRating(40, 10, 0)); // >3 取 2.80 + 0×0.02
        Assert.Equal(2.90, EloCalculator.ComputeRating(40, 10, 5));
        Assert.Equal(2.98, EloCalculator.ComputeRating(40, 10, 9));
    }

    [Fact]
    public void PlacementGamesUseSpecialMultipliers()
    {
        // 定级赛（djs>0 && 赛季场次≤8 && elo<1800）：胜 128×rating，负 28×rating（原版负场也是正值）
        Assert.Equal(128, EloCalculator.ComputeEloDelta(true, 1.0, 1200, 1200, 5, 0));
        Assert.Equal(28, EloCalculator.ComputeEloDelta(false, 1.0, 1200, 1200, 5, 0));
        // 条件不满足（超过 8 场 或 elo≥1800）时走常规档位
        Assert.Equal(20, EloCalculator.ComputeEloDelta(true, 1.0, 1200, 1200, 1, 9));
        Assert.Equal(20, EloCalculator.ComputeEloDelta(true, 1.0, 1800, 1800, 1, 0));
    }

    [Fact]
    public void RegularEloBranchesMatchLegacyTable()
    {
        // 高分方：分差≤800 / >800
        Assert.Equal(20, EloCalculator.ComputeEloDelta(true, 1.0, 1400, 1300, 0, 9));
        Assert.Equal(10, EloCalculator.ComputeEloDelta(true, 1.0, 2200, 1300, 0, 9));
        // 低分方：分差≤800 / >800
        Assert.Equal(30, EloCalculator.ComputeEloDelta(true, 1.0, 1300, 1400, 0, 9));
        Assert.Equal(50, EloCalculator.ComputeEloDelta(true, 1.0, 1300, 2200, 0, 9));
        // 失败：高分方 -50+25 / -50+10；低分方 -30+20 / -10+10
        Assert.Equal(-25, EloCalculator.ComputeEloDelta(false, 1.0, 1400, 1300, 0, 9));
        Assert.Equal(-40, EloCalculator.ComputeEloDelta(false, 1.0, 2200, 1300, 0, 9));
        Assert.Equal(-10, EloCalculator.ComputeEloDelta(false, 1.0, 1300, 1400, 0, 9));
        Assert.Equal(0, EloCalculator.ComputeEloDelta(false, 1.0, 1300, 2200, 0, 9));
    }

    [Fact]
    public void AccountRatingAccumulationFollowsLegacyFormula()
    {
        Assert.Equal(1.5, EloCalculator.UpdateAccountRating(0, 1.5, 1));
        // ((2.0×3 − 1) + 1.5) / 3 = 6.5/3
        Assert.Equal(6.5 / 3, EloCalculator.UpdateAccountRating(2.0, 1.5, 3), 6);
    }
}
