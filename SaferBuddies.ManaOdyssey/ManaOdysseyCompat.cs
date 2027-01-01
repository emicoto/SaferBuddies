// Lune's Note: Mana Odyssey 兼容（0.4：只认确定的爆炸半径；0.5：加范围法术半径和瞄准目标）（只在它启用时由 LoadFolders 加载）。全程反射取它的类型，不在编译期绑定它的 DLL，
// 它改版时最坏只是这里失效并警告一次，主 mod 照常工作（法术伤害退回普通规则：同派系无效化、来访友军减伤）。
//
// 落点范围从哪来：
//  - 爆炸类法术：Mana 每次爆炸前都会调 SpellHarm.Blasting(施法者, 地图, 落点, 半径) 登记，我们同步记一份带半径的账，
//    之后谁在半径内被这个施法者炸到，就知道是多大的范围（爆炸伤害在之后几十 tick 里才结算，所以要记账）。
//  - 范围类法术（SpellFigure.Around(run, 落点, r, …)）：r 就是确定的范围半径，结算是同步的，执行期间记下即可。（0.5）
//  - 其余法术效果（当场结算、延迟结算）：没有确定的半径，返回 0，主 mod 走减伤。
//  瞄准目标（0.5）：法术的 SpellRun.target / targetThing 交给主 mod 判断「这一下原本瞄的是谁」（故意还是误伤）。
//    效果由 SpellRun.Guard() 包着执行，我们在那里记下「当前是哪一发法术」，只用于调试日志说明（含 AreaOf 估算，仅供参考）。
// 性能：这些查询只在「玩家小人打到非敌对小人」时才发生，账本只保留 90 tick 内的爆炸，条目个位数。
// 死亡魔法这类直接调 Pawn.Kill 的秒杀不经过 TakeDamage，按 Lune 的决定不处理。
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SaferBuddies.ManaOdyssey
{
    [StaticConstructorOnStartup]
    public static class ManaOdysseyCompat
    {
        private struct Blast
        {
            public Thing by;
            public Map map;
            public Vector3 at;
            public float radius;
            public int until;
            public object run;   // 登记爆炸那一刻正在执行的法术（可能为空）；调试日志用来说明瞄准的是谁
        }

        private const int BlastLifeTicks = 90;   // 与 Mana 自己的 SpellHarm 账本一致
        private const float BlastMargin = 1.5f;  // 同上：落点周围多算 1.5 格

        private static readonly List<Blast> blasts = new List<Blast>();
        private static readonly List<object> runStack = new List<object>();
        private static readonly List<(object run, float r)> aroundStack = new List<(object, float)>();
        private static readonly Dictionary<Def, float> areaCache = new Dictionary<Def, float>();

        private static MethodInfo spellHarmIs, areaOf, size;
        private static FieldInfo casterField, spellField, targetField, targetThingField;

        static ManaOdysseyCompat()
        {
            try { Init(); }
            catch (Exception e) { Log.Warning("[Safer Buddies] Mana Odyssey compat failed to start, spells use the normal rules: " + e); }
        }

        private static void Init()
        {
            Type spellHarm = AccessTools.TypeByName("ManaOdyssey.SpellHarm");
            Type spellRun = AccessTools.TypeByName("ManaOdyssey.SpellRun");
            Type spellContext = AccessTools.TypeByName("ManaOdyssey.SpellContext");
            Type castAI = AccessTools.TypeByName("ManaOdyssey.ManaCastAI");
            spellHarmIs = spellHarm == null ? null : AccessTools.Method(spellHarm, "Is", new[] { typeof(Thing), typeof(DamageInfo) });
            MethodInfo blasting = spellHarm == null ? null : AccessTools.Method(spellHarm, "Blasting");
            MethodInfo guard = spellRun == null ? null : AccessTools.Method(spellRun, "Guard");
            Type spellFigure = AccessTools.TypeByName("ManaOdyssey.SpellFigure");
            MethodInfo around = spellFigure == null ? null : AccessTools.Method(spellFigure, "Around");
            areaOf = castAI == null ? null : AccessTools.Method(castAI, "AreaOf");
            size = spellContext == null ? null : AccessTools.Method(spellContext, "Size", new[] { typeof(float) });
            casterField = spellContext == null ? null : AccessTools.Field(spellContext, "caster");
            spellField = spellContext == null ? null : AccessTools.Field(spellContext, "spell");
            targetField = spellRun == null ? null : AccessTools.Field(spellRun, "target");             // 只用于调试日志，缺了也不影响判定
            targetThingField = spellRun == null ? null : AccessTools.Field(spellRun, "targetThing");

            if (spellHarmIs == null || blasting == null || guard == null || areaOf == null || size == null || casterField == null || spellField == null)
            {
                Log.Warning("[Safer Buddies] Mana Odyssey has changed (SpellHarm / SpellRun / ManaCastAI not as expected): spells use the normal rules.");
                return;
            }

            var harmony = new Harmony(SaferBuddiesMod.HarmonyId + ".ManaOdyssey");
            harmony.Patch(blasting, postfix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(BlastingPostfix)));
            harmony.Patch(guard,
                prefix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(GuardPrefix)),
                finalizer: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(GuardFinalizer)));

            // 范围半径：缺了也不影响其他部分（只是范围法术退回「没有确定半径 → 减伤」）
            if (around != null && around.GetParameters().Length >= 3 && around.GetParameters()[2].ParameterType == typeof(float))
                harmony.Patch(around,
                    prefix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(AroundPrefix)),
                    finalizer: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(AroundFinalizer)));
            else Log.Warning("[Safer Buddies] Mana Odyssey SpellFigure.Around not found: area spells have no exact radius.");

            PatchLingering(harmony);

            SpellAreaProbe.probe = Probe;
            SpellAreaProbe.explain = Explain;
            SpellAreaProbe.aim = Aim;
            SpellAreaProbe.label = SpellLabel;
            castComponentType = AccessTools.TypeByName("ManaOdyssey.MapComponent_ManaCast");
            if (castComponentType != null)
                foreach (string name in new[] { "timed", "due", "flying", "beams", "preparing" })
                {
                    FieldInfo f = AccessTools.Field(castComponentType, name);
                    if (f != null) busyFields.Add(f);
                }
            if (busyFields.Count > 0) SpellAreaProbe.busy = Busy;
        }

        // ── 残留法术 ──
        // Lune's Note: SpellZone（火墙、风暴地面等法术区域）每隔一段时间自己结算；CinderMine（地雷）等敌人靠近才炸。
        // 这时施法那一发早已结束，查不到施法目标。在它们结算前后告诉主 mod「这是残留法术」。
        // 它们用 After 预约的后续伤害也算；只在残留法术结算期间才包一层，平时只多一次判空。

        private static FieldInfo zoneCaster, thingCaster, zoneCells;
        private static readonly List<IntVec3> oneCell = new List<IntVec3>(1);

        private static void PatchLingering(Harmony harmony)
        {
            Type zone = AccessTools.TypeByName("ManaOdyssey.SpellZone"), mine = AccessTools.TypeByName("ManaOdyssey.CinderMine");
            Type clock = AccessTools.TypeByName("ManaOdyssey.MapComponent_ManaCast");
            MethodInfo burn = zone == null ? null : AccessTools.Method(zone, "Burn");
            MethodInfo burst = mine == null ? null : AccessTools.Method(mine, "Burst");
            MethodInfo after = clock == null ? null : AccessTools.Method(clock, "After", new[] { typeof(int), typeof(Action) });
            zoneCaster = zone == null ? null : AccessTools.Field(zone, "caster");
            thingCaster = mine == null ? null : AccessTools.Field(mine, "caster");
            var exit = new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(LingerFinalizer));
            if (burn != null && zoneCaster != null) harmony.Patch(burn, prefix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(ZonePrefix)), finalizer: exit);
            else Log.Warning("[Safer Buddies] Mana Odyssey SpellZone.Burn not found: spell areas left on the ground may cost goodwill on every hit.");
            if (burst != null && thingCaster != null) harmony.Patch(burst, prefix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(MinePrefix)), finalizer: exit);
            else Log.Warning("[Safer Buddies] Mana Odyssey CinderMine.Burst not found: spell mines may cost goodwill on every hit.");
            // 落地记录：缺了也不影响，只是一律算误伤
            zoneCells = zone == null ? null : AccessTools.Field(zone, "cells");
            var landed = new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(LandedPostfix));
            foreach (Type t in new[] { zone, mine })
            {
                MethodInfo setup = t == null ? null : AccessTools.DeclaredMethod(t, "SpawnSetup", new[] { typeof(Map), typeof(bool) });
                if (setup != null) harmony.Patch(setup, postfix: landed);
            }
            if (after != null) harmony.Patch(after, prefix: new HarmonyMethod(typeof(ManaOdysseyCompat), nameof(AfterPrefix)));
        }

        public static void ZonePrefix(object __instance) => LingeringMagic.Enter(zoneCaster.GetValue(__instance) as Thing, LingeringMagic.RecordOf((Thing)__instance));

        public static void MinePrefix(object __instance) => LingeringMagic.Enter(thingCaster.GetValue(__instance) as Thing, LingeringMagic.RecordOf((Thing)__instance));

        // 法术区域、地雷落地：这时施法那一发还在执行，能拿到瞄准目标。读档重新生成的不记（算误伤）。
        public static void LandedPostfix(Thing __instance, Map map, bool respawningAfterLoad)
        {
            if (respawningAfterLoad) return;
            try
            {
                bool isZone = __instance.GetType() == zoneCaster?.DeclaringType;
                Thing caster = (isZone ? zoneCaster : thingCaster)?.GetValue(__instance) as Thing;
                if (caster?.Faction == null || !caster.Faction.IsPlayer) return;
                object run = null;
                for (int i = runStack.Count - 1; i >= 0 && run == null; i--)
                    if (casterField.GetValue(runStack[i]) == caster) run = runStack[i];
                if (run == null) return;   // 不知道是哪一发：不记，算误伤
                LocalTargetInfo aim = LocalTargetInfo.Invalid;
                if (targetThingField?.GetValue(run) is Thing tt && tt != caster) aim = new LocalTargetInfo(tt);
                else if (targetField?.GetValue(run) is LocalTargetInfo t) aim = t;
                List<IntVec3> cells = isZone ? zoneCells?.GetValue(__instance) as List<IntVec3> : null;
                if (cells == null) { oneCell.Clear(); oneCell.Add(__instance.Position); cells = oneCell; }   // 地雷只看脚下那一格
                LingeringMagic.Remember(__instance, caster, map, aim, cells);
            }
            catch (Exception e) { Log.ErrorOnce("[Safer Buddies] could not note a lingering spell: " + e, 0x53424203); }
        }

        public static void LingerFinalizer() => LingeringMagic.Exit();

        public static void AfterPrefix(ref Action __1)
        {
            if (!LingeringMagic.Active || __1 == null) return;
            __1 = Rewrap(__1, LingeringMagic.Caster, LingeringMagic.Record);
        }

        // 单独一个方法：闭包只在真的要包的时候才分配
        private static Action Rewrap(Action inner, Thing caster, CastRecord record) => () =>
        {
            LingeringMagic.Enter(caster, record);
            try { inner(); }
            finally { LingeringMagic.Exit(); }
        };

        // ── 记账 ──

        public static void BlastingPostfix(Thing by, Map map, Vector3 at, float radius)
        {
            if (map == null || by == null || by.Faction == null || !by.Faction.IsPlayer) return;   // 只有玩家那边的施法才可能误伤友军
            Prune();
            blasts.Add(new Blast { by = by, map = map, at = at, radius = radius, until = Find.TickManager.TicksGame + BlastLifeTicks,
                                   run = runStack.Count > 0 ? runStack[runStack.Count - 1] : null });
        }

        public static void GuardPrefix(object __instance) => runStack.Add(__instance);

        public static void GuardFinalizer()
        {
            if (runStack.Count > 0) runStack.RemoveAt(runStack.Count - 1);
        }

        // SpellFigure.Around(SpellRun run, Vector3 at, float r, …)：按位置取参数，参数名改了也不怕。
        public static void AroundPrefix(object __0, float __2) => aroundStack.Add((__0, __2));

        public static void AroundFinalizer()
        {
            if (aroundStack.Count > 0) aroundStack.RemoveAt(aroundStack.Count - 1);
        }

        /// <summary>正在结算的范围法术（施法者要对得上）。</summary>
        private static bool CurrentAround(Thing instigator, out object run, out float r)
        {
            for (int i = aroundStack.Count - 1; i >= 0; i--)
            {
                if (casterField.GetValue(aroundStack[i].run) == instigator) { run = aroundStack[i].run; r = aroundStack[i].r; return true; }
            }
            run = null; r = 0f;
            return false;
        }

        /// <summary>这一下属于哪一发法术：爆炸账本里登记过的 → 正在结算的范围法术 → 正在执行的法术（施法者要对得上）。</summary>
        private static object RunFor(Thing victim, DamageInfo dinfo)
        {
            Prune();
            Vector3 p = victim.DrawPos;
            for (int i = 0; i < blasts.Count; i++)
            {
                Blast b = blasts[i];
                if (b.run == null || b.by != dinfo.Instigator || b.map != victim.MapHeld) continue;
                float dx = p.x - b.at.x, dz = p.z - b.at.z, r = b.radius + BlastMargin;
                if (dx * dx + dz * dz <= r * r) return b.run;
            }
            if (CurrentAround(dinfo.Instigator, out object around, out _)) return around;
            for (int i = runStack.Count - 1; i >= 0; i--)
                if (casterField.GetValue(runStack[i]) == dinfo.Instigator) return runStack[i];
            return null;
        }

        private static void Prune()
        {
            int now = Find.TickManager.TicksGame;
            for (int i = blasts.Count - 1; i >= 0; i--)
                if (now > blasts[i].until || now < blasts[i].until - BlastLifeTicks) blasts.RemoveAt(i);   // 第二个条件：读了别的档，tick 倒退
        }

        // ── 探针 ──

        private static float Probe(Thing victim, DamageInfo dinfo)
        {
            if (!(bool)spellHarmIs.Invoke(null, new object[] { victim, dinfo })) return -1f;

            // 1. 爆炸账本：同一个施法者、同一张地图、受害者在半径（加边距）内。
            Prune();
            float best = -1f;
            Vector3 p = victim.DrawPos;
            for (int i = 0; i < blasts.Count; i++)
            {
                Blast b = blasts[i];
                if (b.by != dinfo.Instigator || b.map != victim.MapHeld) continue;
                float dx = p.x - b.at.x, dz = p.z - b.at.z, r = b.radius + BlastMargin;
                if (dx * dx + dz * dz <= r * r && b.radius > best) best = b.radius;
            }
            if (best > 0f) return best;
            // 2. 范围类法术：SpellFigure.Around 的 r。
            if (CurrentAround(dinfo.Instigator, out _, out float aroundR) && aroundR > 0f) return aroundR;
            // 3. 当场结算的法术效果、延迟结算的地雷/召唤物/飞行中的法术弹：没有确定的半径 → 0（走减伤）。
            //    0.4 起不再用 ManaCastAI.AreaOf 当半径——那是给 AI 用的最大值，会把小法术也估成大范围。
            return 0f;
        }

        // ── 瞄准目标 ──

        private static LocalTargetInfo Aim(Thing victim, DamageInfo dinfo)
        {
            if (!(bool)spellHarmIs.Invoke(null, new object[] { victim, dinfo })) return LocalTargetInfo.Invalid;
            object run = RunFor(victim, dinfo);
            if (run == null) return LocalTargetInfo.Invalid;
            // targetThing 是法术实际锁定的东西（追踪型），优先；否则用施法时点选的目标（东西或格子）
            if (targetThingField?.GetValue(run) is Thing tt && tt != dinfo.Instigator) return new LocalTargetInfo(tt);
            if (targetField?.GetValue(run) is LocalTargetInfo t && t.IsValid) return t;
            return LocalTargetInfo.Invalid;
        }

        // ── 误伤报告：地图上还有没有进行中的法术 ──
        // MapComponent_ManaCast 的 timed / due（延迟结算）、flying（飞行中的法术弹）、beams（持续光束）、preparing（吟唱中）

        private static Type castComponentType;
        private static readonly List<FieldInfo> busyFields = new List<FieldInfo>();

        private static bool Busy(Map map)
        {
            MapComponent comp = null;
            List<MapComponent> comps = map.components;
            for (int i = 0; i < comps.Count && comp == null; i++)
                if (comps[i].GetType() == castComponentType) comp = comps[i];
            if (comp == null) return false;
            foreach (FieldInfo f in busyFields)
                if (f.GetValue(comp) is System.Collections.ICollection c && c.Count > 0) return true;
            return false;
        }

        // ── 误伤报告：法术显示名 ──

        private static string SpellLabel(Thing victim, DamageInfo dinfo)
        {
            if (victim == null || !(bool)spellHarmIs.Invoke(null, new object[] { victim, dinfo })) return null;
            object run = RunFor(victim, dinfo);
            return run == null ? "SB_ReportSpellUnknown".Translate().ToString() : (spellField.GetValue(run) as Def)?.LabelCap.ToString();
        }

        // ── 调试说明（只在调试日志打开时调用）──

        private static string Explain(Thing victim, DamageInfo dinfo)
        {
            if (!(bool)spellHarmIs.Invoke(null, new object[] { victim, dinfo })) return null;
            Prune();
            Vector3 p = victim.DrawPos;
            for (int i = 0; i < blasts.Count; i++)
            {
                Blast b = blasts[i];
                if (b.by != dinfo.Instigator || b.map != victim.MapHeld) continue;
                float dx = p.x - b.at.x, dz = p.z - b.at.z, r = b.radius + BlastMargin;
                if (dx * dx + dz * dz <= r * r)
                    return $"Mana 法术：爆炸登记 r={b.radius:0.##}（离爆心 {Mathf.Sqrt(dx * dx + dz * dz):0.#} 格）{DescribeRun(b.run, victim)}";
            }
            if (CurrentAround(dinfo.Instigator, out object aroundRun, out float aroundR))
                return $"Mana 法术：范围结算 r={aroundR:0.##}（确定）{DescribeRun(aroundRun, victim)}";
            if (runStack.Count > 0)
            {
                object run = runStack[runStack.Count - 1];
                if (casterField.GetValue(run) == dinfo.Instigator && spellField.GetValue(run) is Def spell)
                {
                    float area = BaseAreaOf(spell);
                    float scaled = area <= 0f ? 0f : (float)size.Invoke(run, new object[] { area });
                    return $"Mana 法术：当场结算，没有确定半径（AreaOf 估算 {area:0.##}，放大后 {scaled:0.##}，不参与判定）{DescribeRun(run, victim)}";
                }
                return "Mana 法术：正在执行的法术不是这个施法者的" + DescribeRun(run, victim);
            }
            return "Mana 法术：延迟结算，查不到是哪一发（地雷/召唤物/飞行中）";
        }

        private static string DescribeRun(object run, Thing victim)
        {
            if (run == null) return "";
            string spell = (spellField.GetValue(run) as Def)?.defName ?? "?";
            string aim = "?";
            bool aimedAtVictim = false;
            if (targetField?.GetValue(run) is LocalTargetInfo t)
            {
                aim = t.HasThing ? DebugLog.Who(t.Thing) : (t.IsValid ? "格子" + t.Cell : "无");
                aimedAtVictim = t.HasThing ? t.Thing == victim : (t.IsValid && t.Cell == victim.Position);
            }
            Thing tt = targetThingField?.GetValue(run) as Thing;
            if (tt == victim) aimedAtVictim = true;
            return $" 法术={spell} 瞄准={aim}{(tt != null && (!(targetField?.GetValue(run) is LocalTargetInfo t2) || t2.Thing != tt) ? " 实际目标=" + DebugLog.Who(tt) : "")}{(aimedAtVictim ? " ★瞄准的就是受害者" : "")}";
        }

        private static float BaseAreaOf(Def spell)
        {
            if (!areaCache.TryGetValue(spell, out float area))
            {
                area = (float)areaOf.Invoke(null, new object[] { spell });
                areaCache[spell] = area;
            }
            return area;
        }
    }
}
