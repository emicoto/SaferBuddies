// Lune's Note: 「手抖」判定：降低射击准度的特质（自动识别，不写死名单）+ 意识 / 操作能力过低（醉酒、重伤、麻醉没退）。
// 能力过低的处理方式由设置决定：不管 / 算手抖（减伤）/ 跳过检定（照常受伤，见 FriendlyFireRules）。
using System.Collections.Generic;
using System.Linq;
using Verse;
using RimWorld;

namespace SaferBuddies
{
    public static class ShakyHands
    {
        private static HashSet<(TraitDef, int)> shakyTraits;

        /// <summary>所有会降低射击准度的特质等级（statOffsets 为负，或 statFactors 小于 1）。启动后第一次用到时扫描一次。</summary>
        public static HashSet<(TraitDef, int)> ShakyTraits
        {
            get
            {
                if (shakyTraits != null) return shakyTraits;
                shakyTraits = new HashSet<(TraitDef, int)>();
                StatDef accuracy = StatDefOf.ShootingAccuracyPawn;
                foreach (TraitDef def in DefDatabase<TraitDef>.AllDefsListForReading)
                {
                    if (def.degreeDatas == null) continue;
                    foreach (TraitDegreeData d in def.degreeDatas)
                    {
                        bool worse = (d.statOffsets?.Any(m => m.stat == accuracy && m.value < 0f) ?? false)
                                  || (d.statFactors?.Any(m => m.stat == accuracy && m.value < 1f) ?? false);
                        if (worse) shakyTraits.Add((def, d.degree));
                    }
                }
                return shakyTraits;
            }
        }

        /// <summary>设置界面里显示：自动识别到了哪些特质。</summary>
        public static string DetectedTraitLabels()
        {
            var labels = new List<string>();
            foreach ((TraitDef def, int degree) in ShakyTraits)
            {
                TraitDegreeData d = def.DataAtDegree(degree);
                labels.Add((d?.label ?? def.label ?? def.defName).CapitalizeFirst());
            }
            labels.Sort();
            return labels.Count == 0 ? "-" : string.Join(", ", labels);
        }

        /// <summary>意识或（人形的）操作低于设定线。</summary>
        public static bool LowCapacity(Pawn p)
        {
            if (p.health?.capacities == null) return false;
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            if (p.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) < s.shakyMinConsciousness) return true;
            // 动物没有「操作」这项能力，只给人形看。
            return p.RaceProps.Humanlike && p.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) < s.shakyMinManipulation;
        }

        /// <summary>调试日志用：列出手抖特质与意识、操作的实际数值。</summary>
        public static string Describe(Pawn p, bool forSpell)
        {
            var parts = new List<string>();
            if (!forSpell && p.story?.traits != null)
                foreach (Trait t in p.story.traits.allTraits)
                    if (ShakyTraits.Contains((t.def, t.Degree))) parts.Add("特质:" + t.LabelCap);
            if (p.health?.capacities != null)
            {
                parts.Add("意识 " + p.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness).ToStringPercent());
                if (p.RaceProps.Humanlike) parts.Add("操作 " + p.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation).ToStringPercent());
            }
            return DebugLog.Who(p) + " " + string.Join(" ", parts);
        }

        /// <summary>手抖吗？forSpell：法术只看能力，射击准度特质不算。</summary>
        public static bool IsShaky(Pawn p, bool forSpell)
        {
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            if (!forSpell && s.shakyTraits && p.story?.traits != null)
            {
                List<Trait> traits = p.story.traits.allTraits;
                for (int i = 0; i < traits.Count; i++)
                    if (ShakyTraits.Contains((traits[i].def, traits[i].Degree))) return true;
            }
            return s.lowCapacityMode == LowCapacityMode.Shaky && LowCapacity(p);
        }
    }
}
