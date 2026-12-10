using System;
using System.Collections.Generic;
using System.Linq;

namespace Rebirth
{
    /// <summary>
    /// 角色等级（车手等级）。曲线与升级奖励都不是拍脑袋写的，直接从客户端 pak 解出来：
    ///   KtLevelSetDef                  → 1..500 级，累计经验 accumExp(L) = 12.5 * L * (L-1)
    ///   KtClientLevelUpRewardSetDef    → 22 档里程碑奖励（level + rewardStockId）
    ///   KtStockCommonDef               → 奖励包内容（st_xxx 展开成 itemId + 数量）
    /// 每局给多少经验/金币是原服务端逻辑，pak 里没有对应表，本地按 assets/data/level-config.json 走。
    /// </summary>
    static class RiderLevel
    {
        /// <summary>卢币物品 id（登录模板里 Cash:503000001 就是界面上的 Lucci）。</summary>
        public const string LucciItemId = "Cash:503000001";

        /// <summary>K 币物品 id（登录模板里 Cash:502000009 就是界面上的 K-COIN）。</summary>
        public const string KcoinItemId = "Cash:502000009";

        /// <summary>里程物品 id（登录模板里 Cash:504000001 就是界面上的 Mileage）。</summary>
        public const string MileageItemId = "Cash:504000001";

        /// <summary>客户端存档里的数量字段是有符号 32 位，到顶再加就不显示了。</summary>
        public const long CountCap = 2147483647;

        static readonly List<long> Thresholds;
        static readonly Dictionary<int, List<object>> Rewards;
        static readonly Dictionary<string, object> Config;

        static RiderLevel()
        {
            Thresholds = J.List(Bundle.Data("level-curve"), "levels")
                .Select(v => J.I(J.Get(J.D(v), "accumExp", 0L))).ToList();
            Rewards = new Dictionary<int, List<object>>();
            foreach (object row in J.List(Bundle.Data("level-rewards"), "milestones"))
            {
                var milestone = J.D(row);
                Rewards[(int)J.I(J.Get(milestone, "level", 0L))] = J.List(milestone, "items");
            }
            Config = Bundle.Data("level-config");
        }

        public static int MaxLevel { get { return Thresholds.Count; } }

        public static long ExpPerRace { get { return J.I(J.Get(Config, "expPerRace", 30L)); } }
        public static long ExpRecordBonus { get { return J.I(J.Get(Config, "expRecordBonus", 20L)); } }
        public static long LucciPerRace { get { return J.I(J.Get(Config, "lucciPerRace", 100L)); } }
        public static long LucciRecordBonus { get { return J.I(J.Get(Config, "lucciRecordBonus", 50L)); } }
        public static long LucciStart { get { return J.I(J.Get(Config, "lucciStart", 50000L)); } }
        public static long KcoinStart { get { return J.I(J.Get(Config, "kcoinStart", 500000L)); } }
        public static long MileageStart { get { return J.I(J.Get(Config, "mileageStart", 120000L)); } }

        /// <summary>该等级所需的累计经验；越界自动夹到 1 / 满级。</summary>
        public static long AccumExp(int level)
        {
            if (level < 1) level = 1;
            if (level > Thresholds.Count) level = Thresholds.Count;
            return Thresholds[level - 1];
        }

        /// <summary>累计经验 → 等级（满级封顶）。</summary>
        public static int LevelForExp(long exp)
        {
            if (exp <= 0) return 1;
            int lo = 0, hi = Thresholds.Count - 1, best = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Thresholds[mid] <= exp) { best = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return best + 1;
        }

        /// <summary>当前等级到下一级还差多少（满级返回 -1）。</summary>
        public static long ExpToNext(int level, long exp)
        {
            if (level >= Thresholds.Count) return -1;
            return Math.Max(0, AccumExp(level + 1) - exp);
        }

        public static bool HasReward(int level) { return Rewards.ContainsKey(level); }

        public static List<int> RewardLevels() { return Rewards.Keys.OrderBy(k => k).ToList(); }

        /// <summary>某级的奖励物品（只读副本）。</summary>
        public static List<object> RewardItems(int level)
        {
            List<object> items;
            return Rewards.TryGetValue(level, out items) ? items.Select(J.Copy).ToList() : J.L();
        }

        /// <summary>等级区间 (from, to] 里所有里程碑等级。</summary>
        public static List<int> LevelsBetween(int from, int to)
        {
            return Rewards.Keys.Where(l => l > from && l <= to).OrderBy(l => l).ToList();
        }
    }
}