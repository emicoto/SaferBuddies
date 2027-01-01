// Lune's Note: 付款入口 4——欠着赔偿的派系有商队或访客来到我方地图时，每一队挑一个人当「收款人」，头顶显示问号；
// 殖民者右键他选「交给他赔偿金」，走过去把白银交给他带回去（用这名殖民者身上的，加上储存区和家园区里没禁用的白银）。
// 开销：没有正在协商的赔偿时，地图组件每 250 tick 只看一个布尔值；画问号只在有收款人且看着这张地图时才画。
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace SaferBuddies.Hegemony
{
    public class MapComponent_CompensationEnvoys : MapComponent
    {
        private readonly List<Pawn> envoys = new List<Pawn>();
        private static readonly Color MarkColor = new Color(1f, 0.85f, 0.2f);

        public MapComponent_CompensationEnvoys(Map map) : base(map) { }

        public static bool IsEnvoy(Pawn p) => p?.MapHeld?.GetComponent<MapComponent_CompensationEnvoys>()?.envoys.Contains(p) == true;

        public override void MapComponentTick()
        {
            if (Find.TickManager.TicksGame % 250 != 0) return;
            CompensationLedger ledger = CompensationLedger.Instance;
            envoys.Clear();
            if (ledger == null || !ledger.HasOpen) return;
            var seenLords = new HashSet<Lord>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.Faction == null || p.Faction.IsPlayer || !p.RaceProps.Humanlike || p.Downed || p.HostileTo(Faction.OfPlayer)) continue;
                if (ledger.OpenFor(p.Faction) == null) continue;
                Lord lord = p.GetLord();
                if (lord == null || !seenLords.Add(lord)) continue;
                // 一队一个：商人优先，其次第一个能走动的人
                Pawn pick = lord.ownedPawns.FirstOrDefault(o => o.Spawned && !o.Downed && o.TraderKind != null)
                         ?? lord.ownedPawns.FirstOrDefault(o => o.Spawned && !o.Downed && o.RaceProps.Humanlike);
                if (pick != null) envoys.Add(pick);
            }
        }

        public override void MapComponentOnGUI()
        {
            if (envoys.Count == 0 || Find.CurrentMap != map || WorldRendererUtility.WorldSelected) return;
            for (int i = 0; i < envoys.Count; i++)
            {
                Pawn p = envoys[i];
                if (p == null || !p.Spawned || p.Map != map) continue;
                GenMapUI.DrawThingLabel(GenMapUI.LabelDrawPosFor(p, 1.1f), "?", MarkColor);
            }
        }
    }

    /// <summary>右键收款人：「交给他赔偿金」。</summary>
    public class FloatMenuOptionProvider_PayCompensation : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;
        protected override bool Undrafted => true;
        protected override bool Multiselect => false;
        protected override bool MechanoidCanDo => false;

        protected override bool AppliesInt(FloatMenuContext context) => CompensationLedger.Instance?.HasOpen == true && PayJob.Def != null;

        protected override FloatMenuOption GetSingleOptionFor(Pawn clickedPawn, FloatMenuContext context)
        {
            Pawn pawn = context.FirstSelectedPawn;
            if (pawn == null || !pawn.IsFreeColonist || !MapComponent_CompensationEnvoys.IsEnvoy(clickedPawn)) return null;
            CompensationIncident inc = CompensationLedger.Instance.OpenFor(clickedPawn.Faction);
            if (inc == null) return null;
            int available = Silver.Count(PayJob.SilverFor(pawn));
            string label = "SBH_EnvoyOption".Translate(clickedPawn.LabelShort, inc.Remaining, available);
            if (available <= 0) return new FloatMenuOption(label + ": " + "SBH_NoSilver".Translate(), null);
            if (!pawn.CanReach(clickedPawn, PathEndMode.Touch, Danger.Deadly)) return new FloatMenuOption(label + ": " + "NoPath".Translate(), null);
            return new FloatMenuOption(label, () => pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(PayJob.Def, clickedPawn), JobTag.Misc));
        }
    }

    public static class PayJob
    {
        public static JobDef Def => def ?? (def = DefDatabase<JobDef>.GetNamedSilentFail("SB_PayCompensation"));
        private static JobDef def;

        /// <summary>这名殖民者能拿出来的白银：身上的、手里的，加上这张地图储存区和家园区里没禁用的。</summary>
        public static IEnumerable<Thing> SilverFor(Pawn pawn)
        {
            foreach (Thing t in pawn.inventory.innerContainer) yield return t;
            if (pawn.carryTracker.CarriedThing != null) yield return pawn.carryTracker.CarriedThing;
            Map map = pawn.Map;
            if (map == null) yield break;
            foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver))
                if (!t.IsForbidden(Faction.OfPlayer) && (t.IsInAnyStorage() || map.areaManager.Home[t.Position])) yield return t;
        }
    }

    public class JobDriver_PayCompensation : JobDriver
    {
        private Pawn Envoy => (Pawn)job.targetA.Thing;

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(TargetIndex.A);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            Toil pay = ToilMaker.MakeToil("PayCompensation");
            pay.initAction = () =>
            {
                Pawn envoy = Envoy;
                if (envoy?.Faction == null) return;
                int paid = Silver.PayFrom(envoy.Faction, PayJob.SilverFor(pawn).ToList());
                if (paid <= 0) Messages.Message("SBH_NoSilver".Translate(), pawn, MessageTypeDefOf.RejectInput, false);
            };
            pay.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return pay;
        }
    }
}
