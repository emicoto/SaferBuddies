// Lune's Note: 来访友军（及其建筑）被误伤时的好感闸门。按派系记账，不进存档（读档后重新开始计）。
// Window：一次中招开启缓冲期，缓冲期内再中招不扣；缓冲期过后再中招又扣一次。
// OncePerDay：殖民地当地的同一天里，只有第一次中招扣。
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace SaferBuddies
{
    public static class GoodwillGate
    {
        /// <summary>
        /// Lune's Note (0.5): 不为空时，这个受害者这次伤害结算的派系通知（Notify_MemberTookDamage / Notify_BuildingTookDamage）整段跳过，
        /// 别的 mod 挂在好感变动上的连带惩罚（如 FactionTerritories2 的记仇）也就不会触发；「袭击了成员/建筑」的好感变动另有兜底拦截。
        /// 只在 Thing.TakeDamage 执行期间有值。
        /// </summary>
        public static Thing suppressFor;

        /// <summary>
        /// Lune's Note (0.5.1): 不为空时，这个受害者这一下是被判成误伤、但闸门放行计分的。
        /// 原版的「袭击了成员/建筑」好感变动把原因改成本 mod 的「误伤」（SB_FriendlyFire），
        /// 排在 Hegemony 之前改，它看到的不是攻击，就不会记仇、扣信任、记赔偿债。
        /// </summary>
        public static Thing relabelFor;

        /// <summary>
        /// Lune's Note (0.5.1): 当前这一下伤害被判成误伤（意图=误伤、其他非敌对派系、来源是玩家这边），不论最后是减伤还是照常。
        /// 给联动模块用（如 Hegemony 联动：误伤致死改走赔偿协商）。只在 Thing.TakeDamage 执行期间有值。
        /// </summary>
        public static Thing accidentalVictim;

        /// <summary>本 mod 的「误伤」好感原因。没有这个 Def（被别的 mod 删掉）时为 null，就不改原因。</summary>
        public static HistoryEventDef FriendlyFireReason => friendlyFireReason ?? (friendlyFireReason = DefDatabase<HistoryEventDef>.GetNamedSilentFail("SB_FriendlyFire"));
        private static HistoryEventDef friendlyFireReason;

        private static readonly Dictionary<int, int> windowStart = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> countedDay = new Dictionary<int, int>();
        private static Game seenGame;

        /// <summary>这一下要不要照常扣好感？</summary>
        /// <summary>
        /// 只读：这个派系现在是不是在缓冲期里（已经因误伤扣过一次，缓冲期还没过）。不开始新的缓冲期。
        /// 0.5.3（Lune 的思路）：派系一旦进入缓冲期，缓冲期内我方对它造成的伤害一律不改好感——不管它现在落在哪一档、
        /// 那一档开没开保护，只有明确判成故意打的照常扣。否则持续伤害把好感扣到 -10 以下后派系掉进「不保护」档，就绕过了缓冲期。
        /// </summary>
        public static bool Buffered(Faction faction, Map map, out string why)
        {
            why = null;
            if (faction == null || seenGame != Current.Game) return false;
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            int id = faction.loadID;
            switch (s.goodwillMode)
            {
                case GoodwillMode.Window:
                {
                    int now = Find.TickManager.TicksGame;
                    int windowTicks = UnityEngine.Mathf.RoundToInt(s.goodwillWindowSeconds * GenTicks.TicksPerRealSecond);
                    if (!windowStart.TryGetValue(id, out int start) || now < start || now - start >= windowTicks) return false;
                    why = $"缓冲期内（还剩 {(windowTicks - (now - start)) / (float)GenTicks.TicksPerRealSecond:0.0} 秒）";
                    return true;
                }
                case GoodwillMode.OncePerDay:
                {
                    int day = map != null
                        ? GenLocalDate.Year(map) * 1000 + GenLocalDate.DayOfYear(map)
                        : Find.TickManager.TicksAbs / GenDate.TicksPerDay;
                    if (!countedDay.TryGetValue(id, out int last) || last != day) return false;
                    why = "今天已经扣过";
                    return true;
                }
                default:
                    return false;
            }
        }

        public static bool ShouldCount(Faction faction, Map map, out string why)
        {
            why = "照常扣";
            if (faction == null) return true;
            if (seenGame != Current.Game)
            {
                seenGame = Current.Game;
                windowStart.Clear();
                countedDay.Clear();
            }
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            int id = faction.loadID;
            switch (s.goodwillMode)
            {
                case GoodwillMode.Window:
                {
                    int now = Find.TickManager.TicksGame;
                    int windowTicks = UnityEngine.Mathf.RoundToInt(s.goodwillWindowSeconds * GenTicks.TicksPerRealSecond);
                    if (windowStart.TryGetValue(id, out int start) && now >= start && now - start < windowTicks)
                    {
                        why = $"缓冲期内（还剩 {(windowTicks - (now - start)) / (float)GenTicks.TicksPerRealSecond:0.0} 秒），不扣";
                        return false;
                    }
                    windowStart[id] = now;
                    why = $"缓冲期外，扣这一次并开始新的 {s.goodwillWindowSeconds:0} 秒缓冲期";
                    return true;
                }
                case GoodwillMode.OncePerDay:
                {
                    int day = map != null
                        ? GenLocalDate.Year(map) * 1000 + GenLocalDate.DayOfYear(map)
                        : Find.TickManager.TicksAbs / GenDate.TicksPerDay;
                    if (countedDay.TryGetValue(id, out int last) && last == day) { why = "今天已经扣过，不扣"; return false; }
                    countedDay[id] = day;
                    why = "今天第一次，扣";
                    return true;
                }
                default:
                    why = "原版：每下都扣";
                    return true;
            }
        }
    }
}
