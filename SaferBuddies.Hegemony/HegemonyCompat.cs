// Lune's Note: Hegemony 联动入口与拦截（0.5.1，2026-12-23）。只在 Hegemony（jaeger972.factionterritories2）启用时由 LoadFolders 加载。
// 不引用 Hegemony 的 DLL：它只按好感变动的「原因」决定记不记仇，我们在它之前把原因改掉即可。
//   · 误伤致死：本体在 Thing.TakeDamage 里标出「当前这一下是误伤」（GoodwillGate.accidentalVictim）；
//     这一下打死了人 → 死亡结算期间「杀了成员」一类的好感变动改记为「误伤」并拦下，改由账本记账，战斗结束后来选择信（1.0）。
//   · 记录误伤扣掉的好感（原因 = SB_FriendlyFire）：付清赔偿后按比例恢复。
//   · 付款入口：在对方城镇地图上的殖民者按钮、到访对方据点的远行队按钮、通讯台对话选项（来访者问号小人见 CompensationEnvoys.cs）。
// 开销：界面钩子（按钮、对话）只在玩家打开时才跑，且先看账本有没有正在协商的赔偿；死亡钩子只在误伤致死时做事。
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SaferBuddies.Hegemony
{
    [StaticConstructorOnStartup]
    public static class HegemonyCompat
    {
        public const string HarmonyId = "Lune.saferbuddies.Hegemony";

        static HegemonyCompat()
        {
            new Harmony(HarmonyId).PatchAll(typeof(HegemonyCompat).Assembly);
            FriendlyFireReport.factionNote = CompensationLedger.ReportNote;   // 误伤报告的好感段补上赔偿协商的状态
            FriendlyFireReportTracker.BattleOver += map => CompensationLedger.Instance?.OnBattleOver(map);   // 1.0：战斗结束时来赔偿选择信
        }

        /// <summary>正在结算死亡的误伤受害者（只在 Pawn.Kill 执行期间有值）。</summary>
        internal static Pawn dyingVictim;

        internal static bool IsDeathReason(HistoryEventDef r) =>
            r == HistoryEventDefOf.MemberKilled || r == HistoryEventDefOf.MemberNeutrallyDied || r == HistoryEventDefOf.MemberCrushed;
    }

    /// <summary>误伤致死：死前记下死者信息，确实死了就交给账本。</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
    public static class Patch_PawnKill
    {
        public struct State
        {
            public bool track;
            public Pawn outer;
            public Faction faction;
            public float value;
            public bool humanlike;
            public string name;
            public TargetInfo where;
            public Map map;
        }

        public static void Prefix(Pawn __instance, out State __state)
        {
            __state = new State { outer = HegemonyCompat.dyingVictim };
            if (__instance == null || __instance.Dead || __instance != GoodwillGate.accidentalVictim) return;
            Faction f = __instance.Faction;
            if (f == null || f.IsPlayer || f.HostileTo(Faction.OfPlayer)) return;
            __state.track = true;
            __state.faction = f;
            __state.value = __instance.MarketValue;
            __state.humanlike = __instance.RaceProps.Humanlike;
            __state.name = __instance.LabelShort;
            __state.map = __instance.MapHeld;
            __state.where = __instance.Spawned ? new TargetInfo(__instance.Position, __instance.Map) : TargetInfo.Invalid;
            HegemonyCompat.dyingVictim = __instance;
        }

        public static void Postfix(Pawn __instance, State __state)
        {
            if (!__state.track || !__instance.Dead) return;
            CompensationLedger.Instance?.RegisterDeath(__state.faction, __state.name, __state.value, __state.humanlike,
                __state.where.IsValid ? new LookTargets(__state.where) : null, __state.map);
        }

        public static void Finalizer(State __state) => HegemonyCompat.dyingVictim = __state.outer;
    }

    /// <summary>
    /// 排在 Hegemony 和本体的好感前缀之前：
    /// 误伤致死结算期间「杀了成员」一类的变动改记为「误伤」并拦下（赔偿协商代替它）；
    /// 并记下原因为「误伤」的好感扣分，给账本算「战斗前的好感」和付清后的恢复量。
    /// </summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    [HarmonyPriority(Priority.First + 200)]
    [HarmonyBefore("jaeger972.factionterritories2", "Lune.saferbuddies")]
    public static class Patch_TryAffectGoodwill
    {
        public static bool Prefix(Faction __instance, Faction other, ref HistoryEventDef reason, ref bool __result, out int __state)
        {
            __state = int.MinValue;
            if (other == null || !(__instance.IsPlayer || other.IsPlayer)) return true;
            Faction them = __instance.IsPlayer ? other : __instance;
            Pawn dying = HegemonyCompat.dyingVictim;
            if (dying != null && HegemonyCompat.IsDeathReason(reason) && dying.Faction == them && GoodwillGate.FriendlyFireReason != null)
            {
                reason = GoodwillGate.FriendlyFireReason;   // 后面的前缀（Hegemony）看到的不是「杀了成员」
                __result = false;
                return false;
            }
            __state = them.GoodwillWith(Faction.OfPlayer);
            return true;
        }

        public static void Postfix(Faction __instance, Faction other, HistoryEventDef reason, int __state)
        {
            if (__state == int.MinValue || reason == null || reason != GoodwillGate.FriendlyFireReason) return;
            Faction them = __instance.IsPlayer ? other : __instance;
            int lost = __state - them.GoodwillWith(Faction.OfPlayer);
            if (lost > 0) CompensationLedger.Instance?.RecordLoss(them, lost);
        }
    }

    /// <summary>付款入口 1：在对方派系的地图上（对方城镇），殖民者的按钮——用这张地图上所有殖民者身上的白银。</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_PawnGizmos
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> values, Pawn __instance)
        {
            foreach (Gizmo g in values) yield return g;
            CompensationLedger ledger = CompensationLedger.Instance;
            if (ledger == null || !ledger.HasOpen || !__instance.IsColonistPlayerControlled || !__instance.Spawned) yield break;
            Map map = __instance.Map;
            Faction owner = map.ParentFaction;
            CompensationIncident inc = ledger.OpenFor(owner);
            if (inc == null) yield break;
            yield return PayCommand.Make(owner, () => ColonistSilver(map));
        }

        private static IEnumerable<Thing> ColonistSilver(Map map)
        {
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
            {
                foreach (Thing t in p.inventory.innerContainer) yield return t;
                if (p.carryTracker.CarriedThing != null) yield return p.carryTracker.CarriedThing;
            }
        }
    }

    /// <summary>付款入口 2：远行队到访对方派系的据点。</summary>
    [HarmonyPatch(typeof(Caravan), nameof(Caravan.GetGizmos))]
    public static class Patch_CaravanGizmos
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> values, Caravan __instance)
        {
            foreach (Gizmo g in values) yield return g;
            CompensationLedger ledger = CompensationLedger.Instance;
            if (ledger == null || !ledger.HasOpen || __instance.Faction != Faction.OfPlayer) yield break;
            Settlement visited = CaravanVisitUtility.SettlementVisitedNow(__instance);
            if (visited == null || ledger.OpenFor(visited.Faction) == null) yield break;
            Caravan caravan = __instance;
            yield return PayCommand.Make(visited.Faction, () => CaravanInventoryUtility.AllInventoryItems(caravan));
        }
    }

    /// <summary>付款入口 3：通讯台和对方通话时多一个选项，用轨道交易信标范围内的白银。</summary>
    [HarmonyPatch(typeof(FactionDialogMaker), nameof(FactionDialogMaker.FactionDialogFor))]
    public static class Patch_FactionDialog
    {
        public static void Postfix(Pawn negotiator, Faction faction, DiaNode __result)
        {
            CompensationLedger ledger = CompensationLedger.Instance;
            CompensationIncident inc = ledger?.OpenFor(faction);
            Map map = negotiator?.Map;
            if (inc == null || map == null || __result?.options == null) return;
            int available = Silver.Count(TradeUtility.AllLaunchableThingsForTrade(map));
            var option = new DiaOption("SBH_DialogPay".Translate(inc.Remaining, available));
            if (available <= 0) option.Disable("SBH_NoSilverBeacon".Translate());
            else
            {
                option.action = () =>
                {
                    int paid = ledger.Pay(faction, available);
                    if (paid > 0) TradeUtility.LaunchThingsOfType(ThingDefOf.Silver, paid, map, null);
                };
                option.resolveTree = true;
            }
            __result.options.Insert(Mathf.Max(0, __result.options.Count - 1), option);
        }
    }

    /// <summary>付款按钮：点下去按现有白银付，最多付到还欠的数。</summary>
    public static class PayCommand
    {
        public static Command_Action Make(Faction faction, System.Func<IEnumerable<Thing>> silverSource)
        {
            CompensationIncident inc = CompensationLedger.Instance.OpenFor(faction);
            int available = Silver.Count(silverSource());
            var cmd = new Command_Action
            {
                defaultLabel = "SBH_PayLabel".Translate(),
                defaultDesc = "SBH_PayDesc".Translate(faction.NameColored, inc.Remaining, available),
                icon = ThingDefOf.Silver.uiIcon,
                action = () =>
                {
                    int paid = Silver.PayFrom(faction, silverSource());
                    if (paid <= 0) Messages.Message("SBH_NoSilver".Translate(), MessageTypeDefOf.RejectInput, false);
                },
            };
            if (available <= 0) cmd.Disable("SBH_NoSilver".Translate());
            return cmd;
        }
    }
}
