// Lune's Note: 补丁一览。
// 1. Thing.TakeDamage 前缀：在扣好感、算内疚、惊动访客之前就拦截（原版在 PreApplyDamage 里扣好感，比 DamageWorker.Apply 早）。
//    0.5 起小人和建筑都管；并维护伤害上下文栈，让连锁伤害沿用外层的瞄准目标。
//    击倒指令的近战先处理；然后控伤模式压伤害；其余交给 FriendlyFireRules。
// 2. 好感闸门（0.5）：缓冲期内这一下的派系通知（成员受伤 / 建筑受损）整段跳过；TryAffectGoodwillWith 前缀兜底拦「袭击了成员/建筑」。
// 3. Projectile.CheckForFreeIntercept 转译：把原版难度里的流弹误伤几率换成 mod 设置里的值（开启覆盖时）。
// 4. 爆炸上下文：Explosion.AffectCell 期间记下「当前是哪一次爆炸」（拿半径）；IED 引爆时给这次爆炸打上「玩家陷阱」标记。
// 5. Building_Trap.SpringChance 后置：自己人踩到自己的陷阱不触发（全关模式下不生效）。
// Lune's Note (0.4): 减伤分两种比例——普通误伤用「减伤保留比例」，制服用「制服保留比例」；好感闸门只对其他派系生效。
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace SaferBuddies
{
    [HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
    public static class Patch_ThingTakeDamage
    {
        public struct State
        {
            public Thing suppressFor;   // 外层的好感闸门目标，结束时还原
            public Thing relabelFor;
            public Thing accidentalVictim;
            public bool pushed;         // 压过伤害上下文栈
            public FriendlyFireReport.VictimEntry report;   // 误伤报告里这一下对应的伤员（结算后补上实际伤害）
            public Map reportMap;
        }

        public static bool Prefix(Thing __instance, ref DamageInfo dinfo, ref DamageWorker.DamageResult __result, out State __state)
        {
            __state = new State { suppressFor = GoodwillGate.suppressFor, relabelFor = GoodwillGate.relabelFor, accidentalVictim = GoodwillGate.accidentalVictim };
            GoodwillGate.suppressFor = GoodwillGate.relabelFor = GoodwillGate.accidentalVictim = null;   // 每一下伤害各自决定，不继承外层的
            // 最便宜的过滤放最前：没有来源、或者打的既不是小人也不是建筑的，当场离开（火、植物、物品、手术失败…）。
            if (dinfo.Instigator == null) return true;
            Pawn victim = __instance as Pawn;
            if (victim == null && !(__instance is Building)) return true;

            System.Text.StringBuilder trace = DebugLog.On ? new System.Text.StringBuilder() : null;
            float before = dinfo.Amount;

            if (victim != null && dinfo.Instigator is Pawn attacker && KnockoutCommand.IsKnockoutHit(attacker, victim, dinfo))
            {
                KnockoutCommand.Convert(victim, ref dinfo);
                if (trace != null) DebugLog.Write($"[{Find.TickManager.TicksGame}] {DebugLog.Who(attacker)} → {DebugLog.Who(victim)} 击倒指令：{before:0.#} 伤害改为 1 点钝伤 + 疼痛");
                return true;
            }

            // 彩蛋：尖叫鸭的伤害固定 0.1～2（无视近战加成），在控伤和防误伤之前定下来。
            EasterEggs.PreDamage(ref dinfo);
            // 控伤模式：先压伤害（和转钝伤），再走防误伤判定。只对小人——控伤的人去砸门、拆敌人的墙照常。
            string control = null;
            if (victim != null && dinfo.Instigator is Pawn controlled) ControlledDamage.Apply(controlled, victim, ref dinfo, out control);

            Verdict verdict = FriendlyFireRules.Evaluate(__instance, dinfo, out bool otherFaction, out LocalTargetInfo aim, out Intent intent, trace);
            // Lune's Note: 不保护的档位不问意图；残留法术释放时就冲着他去的，补记成故意，后面不进缓冲期
            if (otherFaction && intent == Intent.Unknown && LingeringMagic.DeliberateFor(__instance, dinfo)) intent = Intent.Deliberate;
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            // 彩蛋：土豆炸弹、红薯臭弹没有伤害，只有减速/熏晕；「减伤」对它们没意义，受保护的友军直接不吃效果。
            if (verdict == Verdict.Reduce && EasterEggs.IsEffectOnly(dinfo.Def)) verdict = Verdict.Block;
            if (verdict != Verdict.Block) EasterEggs.AfterVerdict(__instance, dinfo);
            string goodwill = null;
            bool result = true;
            switch (verdict)
            {
                case Verdict.Block:
                    __result = new DamageWorker.DamageResult();
                    result = false;
                    break;
                case Verdict.Reduce:
                case Verdict.Subdue:
                    dinfo.SetAmount(FriendlyFireRules.ReducedAmount(dinfo.Amount, verdict == Verdict.Subdue ? s.subdueKeep : s.reducePercent));
                    break;
            }
            // 好感闸门：减伤、制服，以及判成误伤但照常结算的（比如那一档的法术没勾保护）都要过——0.5.3 以前漏了最后一种，持续误伤每一下都扣。
            // 只有原版会把这一下算到玩家头上时才过闸门（敌人踩响你的 IED 时原版算在敌人头上，本来就不扣好感，别白白占掉缓冲期）。
            bool gateable = verdict == Verdict.Reduce || verdict == Verdict.Subdue || (verdict == Verdict.Normal && intent == Intent.Accidental)
                // Lune's Note: 残留法术不论派系落在哪一档都过闸门；不然好感低于 -10 或那一档没开保护时，缓冲期一过又每跳都扣
                || (verdict == Verdict.Normal && otherFaction && intent != Intent.Deliberate && LingeringMagic.Is(dinfo));
            if (gateable && otherFaction)
            {
                    if (dinfo.Instigator.Faction == Faction.OfPlayer)
                    {
                        if (!GoodwillGate.ShouldCount(__instance.Faction, __instance.MapHeld, out goodwill))
                        {
                            GoodwillGate.suppressFor = __instance;
                            if (FriendlyFireReportTracker.Enabled && intent == Intent.Accidental) FriendlyFireReportTracker.Instance?.NoteSuppressed(__instance);
                            goodwill += "（派系通知整段跳过）";
                        }
                        else
                        {
                            GoodwillGate.relabelFor = __instance;
                            goodwill += "（原因改记为「误伤」）";
                        }
                    }
                    else goodwill = "原版不算在玩家头上，不过闸门";
            }
            // 派系已经在缓冲期里：我方对它造成的伤害一律不改好感（不管现在落在哪一档、那一档开没开保护），明确判成故意的除外
            else if (otherFaction && verdict != Verdict.Block && intent != Intent.Deliberate && dinfo.Instigator.Faction == Faction.OfPlayer
                     && GoodwillGate.Buffered(__instance.Faction, __instance.MapHeld, out string buffered))
            {
                GoodwillGate.suppressFor = __instance;
                goodwill = buffered + "，这个派系的好感不变（派系通知整段跳过）";
            }
            if (trace != null && control != null && trace.Length == 0 && verdict == Verdict.Normal)
                DebugLog.Write($"[{Find.TickManager.TicksGame}] {DebugLog.Who(dinfo.Instigator)} → {DebugLog.Who(__instance)} {control}");
            else if (trace != null && control != null) trace.Insert(0, " | " + control);
            if (trace != null && trace.Length > 0)
            {
                string outcome = verdict == Verdict.Block ? "免伤"
                    : verdict == Verdict.Reduce ? $"减伤 {before:0.#} → {dinfo.Amount:0.#}"
                    : verdict == Verdict.Subdue ? $"制服减伤 {before:0.#} → {dinfo.Amount:0.#}"
                    : $"照常 {dinfo.Amount:0.#}";
                DebugLog.Write($"[{Find.TickManager.TicksGame}] {DebugLog.Who(dinfo.Instigator)} → {DebugLog.Who(__instance)} {dinfo.Def?.defName} {before:0.#}{trace} ⇒ {outcome}{(goodwill != null ? " | 好感闸门：" + goodwill : "")}");
            }
            bool accidental = intent == Intent.Accidental && otherFaction && dinfo.Instigator.Faction == Faction.OfPlayer;
            // 误伤（不论减伤还是照常）告诉联动模块：这一下要是打死了人，走误伤的后续处理。
            if (result && accidental) GoodwillGate.accidentalVictim = __instance;
            // 误伤报告：记一笔，实际受到的伤害等结算完在后缀里补上
            if (accidental && FriendlyFireReportTracker.Enabled)
            {
                __state.report = FriendlyFireReportTracker.Instance?.RecordHit(__instance, dinfo, before, verdict == Verdict.Block);
                __state.reportMap = __instance.MapHeld;
            }
            // 这一下结算里引发的连锁伤害继承它的结论（误伤/故意）；没下结论时（打的是敌人等），连锁伤害看它打的是谁。
            if (result)
            {
                DamageContext.Push(dinfo.Instigator, aim.IsValid ? aim : new LocalTargetInfo(__instance), intent);
                __state.pushed = true;
            }
            return result;
        }

        public static void Postfix(Thing __instance, DamageWorker.DamageResult __result, State __state)
        {
            if (__state.report == null) return;
            FriendlyFireReportTracker.Instance?.AddDealt(__state.reportMap, __state.report, __result?.totalDamageDealt ?? 0f, __instance is Pawn p ? p.Dead : __instance.Destroyed);
        }

        public static void Finalizer(State __state)
        {
            GoodwillGate.suppressFor = __state.suppressFor;
            GoodwillGate.relabelFor = __state.relabelFor;
            GoodwillGate.accidentalVictim = __state.accidentalVictim;
            if (__state.pushed) DamageContext.Pop();
        }
    }

    /// <summary>好感闸门拦下的这一下：原版的成员受伤通知整段跳过（扣好感、受伤即敌对、其他 mod 挂在上面的连带惩罚都不触发）。</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.Notify_MemberTookDamage))]
    public static class Patch_FactionNotifyMemberTookDamage
    {
        public static bool Prefix(Faction __instance, Pawn member)
        {
            if (GoodwillGate.suppressFor == null || member != GoodwillGate.suppressFor) return true;
            if (DebugLog.On) DebugLog.Write($"[{Find.TickManager.TicksGame}] 跳过 {__instance.Name} 的成员受伤通知：{DebugLog.Who(member)}");
            return false;
        }
    }

    /// <summary>同上，建筑受损通知。</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.Notify_BuildingTookDamage))]
    public static class Patch_FactionNotifyBuildingTookDamage
    {
        public static bool Prefix(Faction __instance, Building building)
        {
            if (GoodwillGate.suppressFor == null || building != GoodwillGate.suppressFor) return true;
            if (DebugLog.On) DebugLog.Write($"[{Find.TickManager.TicksGame}] 跳过 {__instance.Name} 的建筑受损通知：{DebugLog.Who(building)}");
            return false;
        }
    }

    /// <summary>
    /// 排在 Hegemony（jaeger972.factionterritories2，优先级 800）之前：它只看好感变动的「原因」决定记不记仇。
    /// 排在它前面：拦下的（返回 false）它根本不会执行；闸门放行计分的那一下要让原版照常扣分不能拦，
    /// 所以改掉它看到的原因（ref 参数会传给后面的前缀）。0.5 以前这个前缀排在它后面，所以拦不住它。
    /// </summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    [HarmonyPriority(Priority.First + 100)]
    [HarmonyBefore("jaeger972.factionterritories2")]
    public static class Patch_FactionTryAffectGoodwillWith
    {
        public static bool Prefix(Faction __instance, Faction other, int goodwillChange, ref HistoryEventDef reason, ref bool __result, out int __state)
        {
            __state = int.MinValue;
            if (other != null && (__instance.IsPlayer || other.IsPlayer) && FriendlyFireReportTracker.Enabled)
                __state = (__instance.IsPlayer ? other : __instance).GoodwillWith(Faction.OfPlayer);
            bool attackReason = reason == HistoryEventDefOf.AttackedMember || reason == HistoryEventDefOf.AttackedBuilding;
            // 闸门拦下的（派系通知本该已跳过，这里兜底）和闸门放行计分的：原因都改成「误伤」
            bool block = GoodwillGate.suppressFor != null && attackReason;
            if ((block || (GoodwillGate.relabelFor != null && attackReason)) && GoodwillGate.FriendlyFireReason != null)
                reason = GoodwillGate.FriendlyFireReason;
            // 调试：记下所有对玩家不利的好感变动（不只是误伤）和调用来源，看清楚好感是从哪条线掉的
            if (DebugLog.On && goodwillChange < 0 && (__instance.IsPlayer || (other != null && other.IsPlayer)))
            {
                Faction them = __instance.IsPlayer ? other : __instance;
                DebugLog.Write($"[{Find.TickManager.TicksGame}] 好感 {them?.Name} {goodwillChange} 原因={reason?.defName ?? "无"}（现在 {them?.GoodwillWith(Faction.OfPlayer)}）{(block ? " → 被缓冲期拦下" : " → 生效")} 调用来源：{DebugLog.Callers(6)}");
            }
            if (!block) return true;
            __result = false;
            return false;
        }

        /// <summary>误伤报告：记下原因为「误伤」的好感扣分。</summary>
        public static void Postfix(Faction __instance, Faction other, HistoryEventDef reason, int __state)
        {
            if (__state == int.MinValue || reason == null || reason != GoodwillGate.FriendlyFireReason) return;
            Faction them = __instance.IsPlayer ? other : __instance;
            if (FriendlyFireReportTracker.Enabled) FriendlyFireReportTracker.Instance?.NoteGoodwill(them, __state - them.GoodwillWith(Faction.OfPlayer));
        }
    }

    /// <summary>调试：任何派系与玩家转为敌对的那一刻，记下原因和调用来源（找「突然翻脸」用）。</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.SetRelationDirect))]
    public static class Patch_FactionSetRelationDirect
    {
        public static void Prefix(Faction __instance, Faction other, FactionRelationKind kind, string reason)
        {
            if (!DebugLog.On || kind != FactionRelationKind.Hostile || other == null || !(__instance.IsPlayer || other.IsPlayer)) return;
            Faction them = __instance.IsPlayer ? other : __instance;
            if (them.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile) return;
            DebugLog.Write($"[{Find.TickManager.TicksGame}] 关系转为敌对：{them.Name} 原因={reason ?? "无"} 调用来源：{DebugLog.Callers(8)}");
        }
    }

    [HarmonyPatch(typeof(Projectile), "CheckForFreeIntercept")]
    public static class Patch_ProjectileFriendlyFireChance
    {
        private static readonly FieldInfo vanillaFactor = AccessTools.Field(typeof(Difficulty), nameof(Difficulty.friendlyFireChanceFactor));
        private static readonly MethodInfo ourFactor = AccessTools.Method(typeof(Patch_ProjectileFriendlyFireChance), nameof(Factor));

        public static float Factor(Difficulty difficulty)
        {
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            return s.overrideFriendlyFire ? s.friendlyFireChance : difficulty.friendlyFireChanceFactor;
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool replaced = false;
            foreach (CodeInstruction ins in instructions)
            {
                // 栈上原本是 Difficulty 实例，接着读字段；换成「把实例交给 Factor() 算」。
                if (ins.opcode == OpCodes.Ldfld && ins.operand is FieldInfo f && f == vanillaFactor)
                {
                    CodeInstruction call = new CodeInstruction(OpCodes.Call, ourFactor);
                    call.labels.AddRange(ins.labels);
                    call.blocks.AddRange(ins.blocks);
                    replaced = true;
                    yield return call;
                    continue;
                }
                yield return ins;
            }
            if (!replaced) Log.Warning("[Safer Buddies] friendlyFireChanceFactor not found in Projectile.CheckForFreeIntercept: the friendly fire chance setting has no effect.");
        }
    }

    /// <summary>爆炸上下文：正在逐格结算的是哪一次爆炸；哪些爆炸是玩家的陷阱炸的。</summary>
    public static class ExplosionContext
    {
        private static Explosion current;
        private static Faction pendingTrapFaction;
        // 弱引用表：爆炸结束、被回收后条目自动消失，不用手动清。记派系而不是陷阱本身——IED 一炸就没了。
        private static readonly ConditionalWeakTable<Explosion, Faction> trapBlasts = new ConditionalWeakTable<Explosion, Faction>();

        public static Explosion Current => current;

        public static Faction TrapFactionOf(Explosion e) => trapBlasts.TryGetValue(e, out Faction f) ? f : null;

        [HarmonyPatch(typeof(Explosion), "AffectCell")]
        public static class Patch_ExplosionAffectCell
        {
            public static void Prefix(Explosion __instance, out Explosion __state)
            {
                __state = current;
                current = __instance;
            }

            public static void Finalizer(Explosion __state)
            {
                current = __state;
            }
        }

        [HarmonyPatch(typeof(CompExplosive), "Detonate")]
        public static class Patch_CompExplosiveDetonate
        {
            public static void Prefix(CompExplosive __instance, out Faction __state)
            {
                __state = pendingTrapFaction;
                if (__instance.parent is Building_Trap trap && trap.Faction != null && trap.Faction.IsPlayer) pendingTrapFaction = trap.Faction;
                else pendingTrapFaction = null;
            }

            public static void Finalizer(Faction __state)
            {
                pendingTrapFaction = __state;
            }
        }

        [HarmonyPatch(typeof(Explosion), nameof(Explosion.StartExplosion))]
        public static class Patch_ExplosionStart
        {
            // 前缀：要赶在 StartExplosion 结算第一格之前打上标记。
            public static void Prefix(Explosion __instance)
            {
                if (pendingTrapFaction != null) trapBlasts.AddOrUpdate(__instance, pendingTrapFaction);
                LingeringMagic.MarkBlast(__instance);   // Lune's Note: 残留法术（地雷）引爆的
            }
        }
    }

    [HarmonyPatch(typeof(Building_Trap), "SpringChance")]
    public static class Patch_TrapSpringChance
    {
        public static void Postfix(Building_Trap __instance, Pawn p, ref float __result)
        {
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            if (__result <= 0f || s.Off || !s.trapsNoSpring) return;
            Faction f = __instance.Faction;
            if (f != null && f.IsPlayer && p.Faction == f) __result = 0f;
        }
    }
}
