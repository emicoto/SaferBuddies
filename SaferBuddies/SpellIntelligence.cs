// Lune's Note (1.1): 法术免伤的智力门槛（Lune 的设计）：施法者智力不足时不掷小范围免伤，只走减伤。法术不再看意识 / 操作。
// 智力从哪来：
//   - 装了 Isekai Leveling：它的 INT（IsekaiLeveling.IsekaiComponent.stats.intelligence），上限读它的设置（IsekaiStatAllocation.GetEffectiveMaxStat）。
//   - 没装：原版智识技能等级。上限取 20 与当前殖民者里最高智识的较大者（有 mod 抬高技能上限时跟着变）。
// 全程反射，不在编译期绑定 Isekai Leveling；它改版找不到字段时退回智识技能，并在日志警告一次。
// 没有这两种数据的施法者（动物、机械体）视为够格，不额外惩罚。只在法术误伤判定时调用，开销可忽略。
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaferBuddies
{
    public static class SpellIntelligence
    {
        private static bool probed;
        private static Type compType;
        private static FieldInfo statsField, intField;
        private static MethodInfo maxStatMethod;

        /// <summary>Isekai Leveling 可用吗（类型和字段都找到了）。</summary>
        public static bool UsesIsekai
        {
            get
            {
                Probe();
                return intField != null;
            }
        }

        private static void Probe()
        {
            if (probed) return;
            probed = true;
            compType = AccessTools.TypeByName("IsekaiLeveling.IsekaiComponent");
            if (compType == null) return;
            statsField = AccessTools.Field(compType, "stats");
            Type statsType = statsField?.FieldType;
            intField = statsType != null ? AccessTools.Field(statsType, "intelligence") : null;
            maxStatMethod = statsType != null ? AccessTools.Method(statsType, "GetEffectiveMaxStat") : null;
            if (intField == null) Log.Warning("[Safer Buddies] Isekai Leveling found but its intelligence stat was not; spell checks fall back to the Intellectual skill.");
        }

        /// <summary>当前来源的上限（设置滑条用）。</summary>
        public static int MaxValue
        {
            get
            {
                if (UsesIsekai)
                {
                    try { if (maxStatMethod != null) return Mathf.Max(1, (int)maxStatMethod.Invoke(null, null)); }
                    catch { }
                    return 250;
                }
                int max = SkillRecord.MaxLevel;
                if (Current.Game != null)
                    foreach (Pawn p in PawnsFinder.AllMaps_FreeColonistsSpawned)
                    {
                        SkillRecord r = p.skills?.GetSkill(SkillDefOf.Intellectual);
                        if (r != null && r.Level > max) max = r.Level;
                    }
                return max;
            }
        }

        public static int MinValue => UsesIsekai ? 1 : 0;

        /// <summary>设置里对应当前来源的门槛。</summary>
        public static int Threshold => UsesIsekai ? SaferBuddiesMod.Settings.spellMinIntelligence : SaferBuddiesMod.Settings.spellMinIntellectual;

        /// <summary>施法者的智力；拿不到时返回 -1。</summary>
        public static int ValueOf(Pawn p)
        {
            if (p == null) return -1;
            if (UsesIsekai)
            {
                List<ThingComp> comps = p.AllComps;
                for (int i = 0; i < comps.Count; i++)
                {
                    if (!compType.IsInstanceOfType(comps[i])) continue;
                    try
                    {
                        object stats = statsField.GetValue(comps[i]);
                        if (stats != null) return (int)intField.GetValue(stats);
                    }
                    catch (Exception e) { Log.ErrorOnce("[Safer Buddies] reading Isekai intelligence failed: " + e, 0x53424210); }
                    break;
                }
            }
            SkillRecord skill = p.skills?.GetSkill(SkillDefOf.Intellectual);
            return skill != null ? skill.Level : -1;
        }

        /// <summary>够格掷免伤吗。没有数据的施法者视为够格。</summary>
        public static bool Passes(Pawn p)
        {
            int v = ValueOf(p);
            return v < 0 || v >= Threshold;
        }

        public static string Describe(Pawn p)
        {
            int v = ValueOf(p);
            string src = UsesIsekai ? "Isekai 智力" : "智识";
            return v < 0 ? $"施法者 {DebugLog.Who(p)} 没有{src}数据，视为够格" : $"施法者 {DebugLog.Who(p)} {src} {v}（门槛 {Threshold}）";
        }
    }
}
