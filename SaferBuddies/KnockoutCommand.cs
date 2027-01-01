// Lune's Note: 「击倒」右键指令（设置里打开才出现）。
// 0.4 收紧：只有自由殖民者能下令；目标只限殖民地管理范围内的人和动物（自己派系的殖民者、奴隶、动物，殖民地的囚犯）。
// 征召与非征召都可下令（非征召时是强制指令，打完回去干活）；征召时另外可以放倒暴走中的访客（原版打暴走者不扣好感）。
// 敌人、野生动物、正常的访客一律不出现这个选项。
// 右键活着、没倒地、有血肉之躯的目标 →「击倒 X」→ 用 SB_KnockoutMelee 任务近战（驱动沿用原版 JobDriver_AttackMelee，
// 目标倒地时原版自己会停手）。这个任务里打中目标的近战伤害改成：刀背（钝击）1 点保底 + 叠一层会自己消退的疼痛。
// 原版不让下令攻击同派系的人（CannotAttackSameFactionMember），所以要制服自己人只能用这个指令。
using RimWorld;
using Verse;
using Verse.AI;

namespace SaferBuddies
{
    public static class KnockoutCommand
    {
        private static JobDef jobDef;
        private static HediffDef painDef;

        public static JobDef JobDef => jobDef ??= DefDatabase<JobDef>.GetNamedSilentFail("SB_KnockoutMelee");
        public static HediffDef PainDef => painDef ??= DefDatabase<HediffDef>.GetNamedSilentFail("SB_KnockoutPain");

        /// <summary>只有会痛的血肉之躯能被打晕（机械体不会痛，不出这个选项）。</summary>
        public static bool CanKnockOut(Pawn target) =>
            PainDef != null && !target.Dead && !target.Downed && target.RaceProps.IsFlesh && target.health != null;

        /// <summary>谁能被下令击倒：殖民地管理范围内的人和动物；征召时加上暴走中的（非敌对派系）访客。</summary>
        public static bool IsAllowedTarget(Pawn pawn, Pawn target)
        {
            Faction player = Faction.OfPlayer;
            if (target.Faction == player || target.IsPrisonerOfColony) return true;
            return pawn.Drafted && target.InAggroMentalState && target.Faction != null && !target.Faction.HostileTo(player);
        }

        /// <summary>这一下是不是击倒指令打出来的近战。</summary>
        public static bool IsKnockoutHit(Pawn attacker, Pawn victim, DamageInfo dinfo)
        {
            if (!SaferBuddiesMod.Settings.knockoutCommand || JobDef == null) return false;
            Job job = attacker.CurJob;
            if (job == null || job.def != JobDef || job.targetA.Thing != victim) return false;
            return dinfo.Def != null && !dinfo.Def.isRanged && !dinfo.Def.isExplosive;
        }

        /// <summary>把这一下改成「刀背 1 点 + 疼痛」。</summary>
        public static void Convert(Pawn victim, ref DamageInfo dinfo)
        {
            dinfo.Def = DamageDefOf.Blunt;
            dinfo.SetAmount(1f);
            AddPain(victim);
        }

        private static void AddPain(Pawn victim)
        {
            if (PainDef == null || victim.health == null || !victim.RaceProps.IsFlesh) return;
            float add = SaferBuddiesMod.Settings.knockoutPainPerHit;
            Hediff h = victim.health.hediffSet.GetFirstHediffOfDef(PainDef);
            if (h == null)
            {
                h = HediffMaker.MakeHediff(PainDef, victim);
                h.Severity = add;
                victim.health.AddHediff(h);
            }
            else h.Severity = UnityEngine.Mathf.Min(PainDef.maxSeverity, h.Severity + add);
        }

        /// <summary>和原版近战下令一样的前置检查，但允许对同派系、访客下手。返回 null 表示可以。</summary>
        public static string FailReason(Pawn pawn, Pawn target)
        {
            if (pawn.WorkTagIsDisabled(WorkTags.Violent)) return "IsIncapableOfViolenceLower".Translate(pawn.LabelShort, pawn).CapitalizeFirst();
            if (pawn.meleeVerbs?.TryGetMeleeVerb(target) == null) return "Incapable".Translate().CapitalizeFirst();
            if (pawn.IsColonyMechPlayerControlled && !MechanitorUtility.InMechanitorCommandRange(pawn, target)) return "OutOfCommandRange".Translate().CapitalizeFirst();
            if (!pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly)) return "NoPath".Translate().CapitalizeFirst();
            return null;
        }

        public static void Order(Pawn pawn, Pawn target)
        {
            Job job = JobMaker.MakeJob(JobDef, target);
            job.killIncappedTarget = false;
            pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
        }
    }

    /// <summary>右键菜单：自由殖民者对单个目标出「击倒」选项（征召、非征召都有）。原版会自动发现所有 FloatMenuOptionProvider 子类。</summary>
    public class FloatMenuOptionProvider_Knockout : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;
        protected override bool Undrafted => true;
        protected override bool Multiselect => false;
        protected override bool MechanoidCanDo => false;

        protected override bool AppliesInt(FloatMenuContext context) =>
            SaferBuddiesMod.Settings.knockoutCommand && KnockoutCommand.JobDef != null;

        protected override FloatMenuOption GetSingleOptionFor(Pawn clickedPawn, FloatMenuContext context)
        {
            Pawn pawn = context.FirstSelectedPawn;
            if (pawn == null || !pawn.IsFreeColonist || clickedPawn == pawn || !clickedPawn.Spawned) return null;
            if (!KnockoutCommand.CanKnockOut(clickedPawn) || !KnockoutCommand.IsAllowedTarget(pawn, clickedPawn)) return null;
            string label = "SB_KnockoutOption".Translate(clickedPawn.LabelShort, clickedPawn);
            string fail = KnockoutCommand.FailReason(pawn, clickedPawn);
            if (fail != null) return new FloatMenuOption(label + ": " + fail, null);
            var option = new FloatMenuOption(label, () =>
            {
                FleckMaker.Static(clickedPawn.DrawPos, clickedPawn.Map, FleckDefOf.FeedbackMelee);
                KnockoutCommand.Order(pawn, clickedPawn);
            }, MenuOptionPriority.VeryLow);
            return option;
        }
    }
}
