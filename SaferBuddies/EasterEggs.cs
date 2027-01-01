// Lune's Note: 彩蛋武器（尖叫鸭、金华火腿、土豆炸弹、红薯臭弹）的代码部分。
//   - 尖叫鸭：伤害在 TakeDamage 前缀里改成 0.1～2 随机（无视近战加成），之后才走控伤与防误伤；没被免伤时给对方「被鸭子敲了」。
//   - 土豆炸弹 / 红薯臭弹：只有效果（减速 / 熏晕）没有伤害。防误伤判成「减伤」时直接当免伤，受保护的友军不吃效果。
//   - 封条火腿：地上右键撕封条走原版「使用物品」（XML 里配好）；拿在手上时按钮栏多一个「撕掉封条」，撕开的火腿放进背包。
//   - 所有商人：启动时往每个 TraderKindDef 里加一个货单生成器，每样彩蛋各有 10% 几率出现。
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace SaferBuddies
{
    [DefOf]
    public static class SBDefOf
    {
        public static ThingDef SB_ScreamingDuck;
        public static ThingDef SB_JinhuaHamSealed;
        public static ThingDef SB_JinhuaHam;
        public static ThingDef SB_PotatoBomb;
        public static ThingDef SB_StinkBomb;
        public static DamageDef SB_PotatoDaze;
        public static DamageDef SB_StinkStun;
        public static ThoughtDef SB_DuckBonked;
        public static HediffDef SB_PotatoDazed;

        static SBDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(SBDefOf)); }
    }

    public static class EasterEggs
    {
        public const float DuckMin = 0.1f, DuckMax = 2f;
        public const int StinkStunTicks = 180;   // 3 秒

        public static bool IsDuckHit(DamageInfo dinfo) => dinfo.Weapon != null && dinfo.Weapon == SBDefOf.SB_ScreamingDuck;

        /// <summary>只有效果、没有伤害的彩蛋伤害类型。</summary>
        public static bool IsEffectOnly(DamageDef def) => def != null && (def == SBDefOf.SB_PotatoDaze || def == SBDefOf.SB_StinkStun);

        /// <summary>在控伤、防误伤之前调用：鸭子的伤害固定在 0.1～2。</summary>
        public static void PreDamage(ref DamageInfo dinfo)
        {
            if (IsDuckHit(dinfo)) dinfo.SetAmount(Rand.Range(DuckMin, DuckMax));
        }

        /// <summary>伤害确定会落下时调用（没被免伤）。</summary>
        public static void AfterVerdict(Thing victim, DamageInfo dinfo)
        {
            if (IsDuckHit(dinfo) && victim is Pawn p && !p.Dead)
                p.needs?.mood?.thoughts?.memories?.TryGainMemory(SBDefOf.SB_DuckBonked, dinfo.Instigator as Pawn);
        }

        /// <summary>把拿在手上的封条火腿撕开：武器消失，可食用的火腿放进背包（背包放不下就放脚边）。</summary>
        public static void UnsealEquippedHam(Pawn pawn)
        {
            ThingWithComps sealedHam = pawn.equipment?.Primary;
            if (sealedHam == null || sealedHam.def != SBDefOf.SB_JinhuaHamSealed) return;
            pawn.equipment.DestroyEquipment(sealedHam);
            Thing ham = ThingMaker.MakeThing(SBDefOf.SB_JinhuaHam);
            if (!pawn.inventory.innerContainer.TryAdd(ham) && pawn.MapHeld != null)
                GenPlace.TryPlaceThing(ham, pawn.PositionHeld, pawn.MapHeld, ThingPlaceMode.Near);
        }
    }

    /// <summary>土豆炸弹：不造成伤害，给 10 秒「被土豆砸懵」（再被砸就重新计时）。</summary>
    public class DamageWorker_PotatoDaze : DamageWorker
    {
        public override DamageResult Apply(DamageInfo dinfo, Thing victim)
        {
            if (victim is Pawn p && !p.Dead && p.health != null)
            {
                Hediff old = p.health.hediffSet.GetFirstHediffOfDef(SBDefOf.SB_PotatoDazed);
                if (old != null) p.health.RemoveHediff(old);
                p.health.AddHediff(SBDefOf.SB_PotatoDazed);
            }
            return new DamageResult();
        }
    }

    /// <summary>红薯臭弹：不造成伤害，血肉之躯被熏晕 3 秒（机械体没鼻子）。臭气本身由原版 RotStink 气体处理。</summary>
    public class DamageWorker_StinkStun : DamageWorker
    {
        public override DamageResult Apply(DamageInfo dinfo, Thing victim)
        {
            if (victim is Pawn p && !p.Dead && p.RaceProps.IsFlesh && p.stances != null)
                p.stances.stunner.StunFor(EasterEggs.StinkStunTicks, dinfo.Instigator, addBattleLog: true, showMote: true);
            return new DamageResult();
        }
    }

    /// <summary>所有商人：每样彩蛋各 10% 几率带上一件。也让商人愿意收购这些东西。</summary>
    public class StockGenerator_SBEasterEggs : StockGenerator
    {
        public const float Chance = 0.10f;

        private static IEnumerable<ThingDef> ForSale()
        {
            yield return SBDefOf.SB_ScreamingDuck;
            yield return SBDefOf.SB_JinhuaHamSealed;
            yield return SBDefOf.SB_PotatoBomb;
            yield return SBDefOf.SB_StinkBomb;
        }

        public override IEnumerable<Thing> GenerateThings(PlanetTile forTile, Faction faction = null)
        {
            foreach (ThingDef def in ForSale())
                if (def != null && Rand.Chance(Chance)) yield return ThingMaker.MakeThing(def);
        }

        public override bool HandlesThingDef(ThingDef thingDef) =>
            thingDef == SBDefOf.SB_ScreamingDuck || thingDef == SBDefOf.SB_JinhuaHamSealed || thingDef == SBDefOf.SB_JinhuaHam
            || thingDef == SBDefOf.SB_PotatoBomb || thingDef == SBDefOf.SB_StinkBomb;
    }

    [StaticConstructorOnStartup]
    public static class EasterEggStartup
    {
        static EasterEggStartup()
        {
            foreach (TraderKindDef trader in DefDatabase<TraderKindDef>.AllDefsListForReading)
            {
                if (trader.stockGenerators == null) continue;
                var gen = new StockGenerator_SBEasterEggs();
                gen.ResolveReferences(trader);
                trader.stockGenerators.Add(gen);
            }
            // 撕封条的右键文字走翻译（CompProperties 的字符串没法稳定地用 DefInjected 指到）。
            CompProperties_Usable usable = SBDefOf.SB_JinhuaHamSealed?.GetCompProperties<CompProperties_Usable>();
            if (usable != null) usable.useLabel = "SB_UnsealHam".Translate();
        }
    }

    /// <summary>拿着封条火腿的玩家小人：按钮栏多一个「撕掉封条」。</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_PawnGetGizmos_UnsealHam
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> gizmos, Pawn __instance)
        {
            foreach (Gizmo g in gizmos) yield return g;
            if (__instance.Faction != Faction.OfPlayer || __instance.Dead) yield break;
            ThingWithComps primary = __instance.equipment?.Primary;
            if (primary == null || primary.def != SBDefOf.SB_JinhuaHamSealed) yield break;
            Pawn pawn = __instance;
            yield return new Command_Action
            {
                defaultLabel = "SB_UnsealHam".Translate(),
                defaultDesc = "SB_UnsealHamDesc".Translate(),
                icon = primary.def.uiIcon,
                action = () => EasterEggs.UnsealEquippedHam(pawn),
            };
        }
    }
}
