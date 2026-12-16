namespace Zytter.Core.Battle;

/// <summary>
/// 复刻旧版客户端 Fight.getElo() / getRank() 的结算数值表（Fight.java 8555~8637）：
/// 技术评分 Rating = 累计造成伤害 / 累计承受伤害（保留两位，超过 3 时取 2.80 + 0.02×随机0~9），
/// 天梯 Elo 增减按 定级赛 / 分差≤800 / 分差&gt;800 / 高低分方 多档计算。
/// </summary>
public static class EloCalculator
{
    public static double Round2(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Java Math.round(double)：floor(x + 0.5)。</summary>
    private static int JavaRound(double value) => (int)Math.Floor(value + 0.5);

    /// <summary>
    /// 计算本场技术分 Rating。
    /// damage/hurt 为累计造成/承受伤害（不足 1 时按 1 处理，与原版一致）；
    /// randomRoll 为 0~9 的随机整数（仅 Rating&gt;3 时使用：2.80 + randomRoll×0.02）。
    /// </summary>
    public static double ComputeRating(double damage, double hurt, int randomRoll = 0)
    {
        if (damage <= 0) damage = 1;
        if (hurt <= 0) hurt = 1;
        double rating = Round2(damage / hurt);
        if (rating > 3)
        {
            int roll = Math.Clamp(randomRoll, 0, 9);
            rating = 2.80 + roll * 0.02;
        }
        return Round2(rating);
    }

    /// <summary>
    /// 计算 Elo 变动（可正可负）。参数均为本场结算前的值：
    /// placementsLeft=定级赛剩余场数，seasonGamesBefore=本赛季已打场次（= 胜+负）。
    /// </summary>
    public static int ComputeEloDelta(bool win, double rating, int myElo, int opponentElo, int placementsLeft, int seasonGamesBefore)
    {
        bool placementSpecial = placementsLeft > 0 && seasonGamesBefore <= 8 && myElo < 1800;
        if (win)
        {
            if (placementSpecial)
                return JavaRound(rating * 128);

            if (myElo >= opponentElo)
                return myElo - opponentElo <= 800
                    ? JavaRound(rating * 20)
                    : JavaRound(rating * 10);

            return opponentElo - myElo <= 800
                ? JavaRound(rating * 30)
                : 10 + JavaRound(rating * 40);
        }
        else
        {
            if (placementSpecial)
                return JavaRound(rating * 28);

            if (myElo >= opponentElo)
                return myElo - opponentElo <= 800
                    ? -50 + JavaRound(rating * 25)
                    : -50 + JavaRound(rating * 10);

            return opponentElo - myElo <= 800
                ? -30 + JavaRound(rating * 20)
                : -10 + JavaRound(rating * 10);
        }
    }

    /// <summary>
    /// 原版 Rating 累计公式（Fight.java 1387~1388）：
    /// 第 1 场直接取本场 Rating；之后 = ((旧 Rating × 新总场次 − 1) + 本场 Rating) / 新总场次。
    /// </summary>
    public static double UpdateAccountRating(double oldRating, double matchRating, int newSeasonGames)
    {
        if (newSeasonGames <= 1)
            return matchRating;
        return ((oldRating * newSeasonGames - 1) + matchRating) / newSeasonGames;
    }
}
