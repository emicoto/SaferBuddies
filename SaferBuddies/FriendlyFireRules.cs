// Lune's Note: 误伤判定核心（0.5：意图判定 + 建筑保护）。判定顺序：
//   1. 认来源：玩家陷阱炸的 / 玩家小人（含殖民地囚犯，只用于「反抗」）/ 玩家炮塔迫击炮 / 玩家陷阱建筑。
//   2. 受害者：小人或建筑（有耐久的）。野生动物、无主建筑、敌对派系不管（殖民地的囚犯、奴隶例外）。
//   3. 情景（只对小人）：斗殴 / 反抗 / 制服。失控者、囚犯、奴隶打建筑一律不保护。
//   4. 态度：同派系小人一个开关、自家建筑一个「防拆家」开关；其他派系「同盟 / 友好 / 中立」各一个开关；好感 < -10 不保护。
//   5. 意图（同派系小人除外）：看这一下原本瞄的是谁——
//        伤害自带的瞄准目标 → 爆炸的瞄准目标 → Mana 法术的施法目标 → 外层伤害（连锁伤害）的目标 → 炮塔/小人当前攻击的目标。
//        瞄的就是受害者，或瞄的是另一个受保护的目标 → 故意，不保护；瞄的是敌人/野兽 → 误伤，保护；
//        都查不到：陷阱算误伤；小人和炮塔看地图上有没有活着的敌人（有 → 误伤，没有 → 故意）。
//      0.5 起不再看征召状态，也不再用交战半径。
//   6. 真免伤模式：到此一律免伤。
//   7. 概率模式按伤害类型：爆炸扩散按档位（不处理/减伤/免伤）；Mana 法术按档位，确定的范围半径在小范围内有几率免伤；
//      其他（枪、近战、炮塔子弹）清醒可控按几率免伤，没免掉或手抖就减伤。
// 击倒指令不走这里，由补丁先行处理。全关模式直接放行。
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Verse;
using Verse.AI;
using RimWorld;

namespace SaferBuddies
{
    /// <summary>一次伤害的处理结果。Subdue = 制服用的减伤（单独的保留比例）。</summary>
    public enum Verdict { Normal, Block, Reduce, Subdue }

    public enum DamageKind { Direct, Blast, Spell }

    public enum Intent { Unknown, Accidental, Deliberate }

    /// <summary>
    /// 法术探针：兼容模块（如 Mana Odyssey）在启动时填入。
    /// probe 返回值：小于 0 = 不是法术；大于等于 0 = 是法术，数值是确定的范围半径（0 = 没有确定半径）。
    /// aim 返回这一下所属法术的施法目标（查不到返回 LocalTargetInfo.Invalid）。
    /// </summary>
    public static class SpellAreaProbe
    {
        public static System.Func<Thing, DamageInfo, float> probe;
        /// <summary>调试日志用：说明这一下是哪发法术、半径从哪来、瞄准的是谁。不是法术返回 null。</summary>
        public static System.Func<Thing, DamageInfo, string> explain;
        public static System.Func<Thing, DamageInfo, LocalTargetInfo> aim;
        /// <summary>误伤报告用：这一下所属法术的显示名（参数：受害者、伤害；不是法术返回 null）。</summary>
        public static System.Func<Thing, DamageInfo, string> label;

        /// <summary>误伤报告用：这张地图上还有没有正在等待或运行的法术效果（延迟结算、飞行中、持续光束、吟唱中）。</summary>
        public static System.Func<Map, bool> busy;

        public static bool BusyOn(Map map)
        {
            if (busy == null || map == null) return false;
            try { return busy(map); }
            catch { return false; }
        }

        public static string LabelOf(Thing victim, DamageInfo dinfo)
        {
            if (label == null) return null;
            try { return label(victim, dinfo); }
            catch { return null; }
        }

        public static float RadiusOf(Thing victim, DamageInfo dinfo)
        {
            if (probe == null) return -1f;
            try { return probe(victim, dinfo); }
            catch (System.Exception e)
            {
                Log.ErrorOnce("[Safer Buddies] spell probe failed: " + e, 0x53424201);
                return -1f;
            }
        }

        public static string Explain(Thing victim, DamageInfo dinfo)
        {
            if (explain == null) return null;
            try { return explain(victim, dinfo); }
            catch (System.Exception e) { return "法术说明失败: " + e.Message; }
        }

        public static LocalTargetInfo AimOf(Thing victim, DamageInfo dinfo)
        {
            if (aim == null) return LocalTargetInfo.Invalid;
            try { return aim(victim, dinfo); }
            catch (System.Exception e)
            {
                Log.ErrorOnce("[Safer Buddies] spell aim probe failed: " + e, 0x53424202);
                return LocalTargetInfo.Invalid;
            }
        }
    }

    // Lune's Note: 残留法术（法术区域、地雷）。施法早就结束，它们自己计时结算，查不到施法目标；
    // 施法者此刻在干什么也和它无关。默认算误伤，否则会落到「地图上没有敌人 → 故意」的兜底，每一跳都扣好感。
    // 落地那一刻由兼容模块记下「何时释放、瞄的是谁、冲着哪些友军去的」（CastRecord），之后只对名单上的友军算故意。
    // 记录只在内存里，不进存档（Lune 定的）；读档后没有记录，算误伤。
    /// <summary>一个残留法术落地那一刻的记录。</summary>
    public sealed class CastRecord
    {
        public int tick;
        public LocalTargetInfo aim;
        public Thing hostile;   // 当时地图上的敌人（没有为 null）
        public readonly HashSet<Thing> deliberate = new HashSet<Thing>();   // 释放时就是冲着他们去的

        public string Describe()
        {
            string at = aim.HasThing ? DebugLog.Who(aim.Thing) : aim.IsValid ? "格子" + aim.Cell : "无";
            return $"{(Find.TickManager.TicksGame - tick) / (float)GenTicks.TicksPerRealSecond:0.0} 秒前释放（tick {tick}），当时瞄准={at}，地图上{(hostile != null ? "有敌人" : "没有敌人")}";
        }
    }

    /// <summary>残留法术的结算范围。兼容模块在残留法术结算前后调 Enter / Exit。</summary>
    public static class LingeringMagic
    {
        private struct Frame { public Thing caster; public CastRecord record; }
        private static readonly List<Frame> frames = new List<Frame>();
        // 残留法术 → 落地记录；弱引用，法术消失后自动清理
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Thing, CastRecord> records = new System.Runtime.CompilerServices.ConditionalWeakTable<Thing, CastRecord>();
        // 地雷的爆炸要好几 tick 才逐格结算完，那时已经离开 Enter/Exit，所以把爆炸本身标上（弱引用，自动清理）
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Explosion, CastRecord> blasts = new System.Runtime.CompilerServices.ConditionalWeakTable<Explosion, CastRecord>();
        private static readonly CastRecord unknown = new CastRecord();   // 没有记录时的占位

        public static bool Active => frames.Count > 0;
        public static Thing Caster => frames.Count > 0 ? frames[frames.Count - 1].caster : null;
        public static CastRecord Record => frames.Count > 0 ? frames[frames.Count - 1].record : null;

        public static void Enter(Thing caster, CastRecord record) => frames.Add(new Frame { caster = caster, record = record });

        public static void Exit()
        {
            if (frames.Count > 0) frames.RemoveAt(frames.Count - 1);
        }

        public static CastRecord RecordOf(Thing magic) => records.TryGetValue(magic, out CastRecord r) ? r : null;

        /// <summary>
        /// 残留法术落地时记一笔。直接瞄着某个友军（或正好瞄他站的那格、格子上没有敌人）→ 对他算故意；
        /// 瞄的是敌人、或地图上有敌人 → 其他人都算误伤；没有敌人时，当场就站在 cells 里的友军也算故意。
        /// </summary>
        public static void Remember(Thing magic, Thing caster, Map map, LocalTargetInfo aim, List<IntVec3> cells)
        {
            var r = new CastRecord { tick = Find.TickManager.TicksGame, aim = aim, hostile = CombatCheck.HostileOnMap(map) };
            if (aim.HasThing && aim.Thing != caster && FriendlyFireRules.Classify(aim, aim.Thing, caster, out _) == Intent.Deliberate) r.deliberate.Add(aim.Thing);
            if (aim.IsValid && !aim.HasThing && aim.Cell.InBounds(map)) AddStanding(r, aim, caster, map, aim.Cell, false);
            bool atEnemy = aim.HasThing && aim.Thing != caster && (aim.Thing is Pawn || aim.Thing is Building) && aim.Thing.HostileTo(Faction.OfPlayer);
            if (r.hostile == null && !atEnemy)
                for (int i = 0; i < cells.Count; i++)
                    if (cells[i].InBounds(map)) AddStanding(r, aim, caster, map, cells[i], true);
            records.AddOrUpdate(magic, r);
        }

        private static void AddStanding(CastRecord r, LocalTargetInfo aim, Thing caster, Map map, IntVec3 cell, bool anyone)
        {
            List<Thing> here = cell.GetThingList(map);
            for (int i = 0; i < here.Count; i++)
            {
                if (!(here[i] is Pawn p) || p == caster || p.Dead || p.Faction == null || p.Faction.IsPlayer || p.HostileTo(Faction.OfPlayer)) continue;
                if (anyone || FriendlyFireRules.Classify(aim, p, caster, out _) == Intent.Deliberate) r.deliberate.Add(p);
            }
        }

        public static void MarkBlast(Explosion e)
        {
            if (Active) blasts.AddOrUpdate(e, Record ?? unknown);
        }

        /// <summary>这一下是不是残留法术打的。</summary>
        public static bool Is(DamageInfo dinfo) => Is(dinfo, out _);

        /// <summary>record：落地记录，没有（读过档）为 null。</summary>
        public static bool Is(DamageInfo dinfo, out CastRecord record)
        {
            record = null;
            Explosion boom = ExplosionContext.Current;
            if (boom != null)
            {
                if (!blasts.TryGetValue(boom, out record)) return false;
                if (record == unknown) record = null;
                return true;
            }
            if (!Active || dinfo.Instigator == null || dinfo.Instigator != Caster) return false;
            record = Record;
            return true;
        }

        /// <summary>这一下是残留法术打的，而且释放时就是冲着这个受害者去的。</summary>
        public static bool DeliberateFor(Thing victim, DamageInfo dinfo) => Is(dinfo, out CastRecord r) && r != null && r.deliberate.Contains(victim);
    }

    /// <summary>伤害来源。</summary>
    public struct DamageSource
    {
        public Pawn pawn;             // 亲手出手的小人（玩家小人，或殖民地囚犯）
        public bool prisonerAttacker; // 出手的是殖民地囚犯（只用于「反抗」情景）
        public Building_Turret turret;
        public bool trap;             // 陷阱（IED、尖刺）：不会瞄准，查不到目标时算误伤
        public Pawn controller;       // 看「清醒可控」的人：小人本人 / 有人操作的炮塔的操作员；自动炮塔与陷阱为 null，视为清醒
        public DamageKind kind;
        public float radius;          // 确定的范围半径（0 = 没有）
    }

    /// <summary>交战判定：这张地图上有没有活着、在威胁玩家的敌人。走原版的敌对目标缓存，结果按地图缓存 1 秒。</summary>
    public static class CombatCheck
    {
        private static readonly Dictionary<int, (int tick, Thing first)> cache = new Dictionary<int, (int, Thing)>();
        private static Game seenGame;

        /// <summary>返回找到的第一个敌人（没有返回 null）。</summary>
        public static Thing HostileOnMap(Map map)
        {
            if (map == null) return null;
            if (seenGame != Current.Game) { seenGame = Current.Game; cache.Clear(); }
            int now = Find.TickManager.TicksGame;
            if (cache.TryGetValue(map.uniqueID, out var c) && now >= c.tick && now - c.tick < GenTicks.TicksPerRealSecond) return c.first;
            Thing first = null;
            foreach (IAttackTarget t in map.attackTargetsCache.TargetsHostileToFaction(Faction.OfPlayer))
            {
                Thing th = t.Thing;
                if (th == null || !th.Spawned) continue;
                if (!GenHostility.IsActiveThreatTo(t, Faction.OfPlayer)) continue;   // 倒地、休眠、没在威胁的不算
                first = th;
                break;
            }
            if (cache.Count > 64) cache.Clear();
            cache[map.uniqueID] = (now, first);
            return first;
        }
    }

    /// <summary>
    /// 伤害上下文栈：一次伤害结算里又引发的伤害（各种追加伤害、连锁效果）属于同一次攻击。
    /// 外层已经判出误伤/故意的，连锁伤害直接继承这个结论；外层没下结论（比如打的是敌人）时，才看外层打的是谁。
    /// 0.5.2 修正：之前只传「瞄准目标」，外层找不到目标时用受害者本身代替，导致打同一个目标的追加伤害被判成「故意」。
    /// 由 Thing.TakeDamage 的前缀压栈、终结器出栈。
    /// </summary>
    public static class DamageContext
    {
        private struct Frame { public Thing instigator; public LocalTargetInfo aim; public Intent intent; }
        private static readonly List<Frame> frames = new List<Frame>();

        public static void Push(Thing instigator, LocalTargetInfo aim, Intent intent) => frames.Add(new Frame { instigator = instigator, aim = aim, intent = intent });

        public static void Pop()
        {
            if (frames.Count > 0) frames.RemoveAt(frames.Count - 1);
        }

        /// <summary>同一个攻击者的外层伤害：它的结论和它打的目标。没有外层返回 false。</summary>
        public static bool Outer(Thing instigator, out Intent intent, out LocalTargetInfo aim)
        {
            for (int i = frames.Count - 1; i >= 0; i--)
                if (frames[i].instigator == instigator) { intent = frames[i].intent; aim = frames[i].aim; return true; }
            intent = Intent.Unknown;
            aim = LocalTargetInfo.Invalid;
            return false;
        }
    }

    public static class FriendlyFireRules
    {
        /// <summary>派系 → 档位。好感按 Lune 的线：同盟关系 / 友好 ≥25 / 中立 -10~25 / 更低不保护。</summary>
        public static Tier TierOf(Faction f)
        {
            if (f == null) return Tier.Unprotected;
            if (f.IsPlayer) return Tier.Same;
            Faction player = Faction.OfPlayer;
            if (f.HostileTo(player)) return Tier.Unprotected;
            if (f.RelationKindWith(player) == FactionRelationKind.Ally) return Tier.Ally;
            int goodwill = f.GoodwillWith(player);
            if (goodwill >= 25) return Tier.Friendly;
            if (goodwill >= -10) return Tier.Neutral;
            return Tier.Unprotected;
        }

        /// <summary>认出来源。认不出返回 false，伤害原样放行。</summary>
        public static bool TryResolveSource(DamageInfo dinfo, out DamageSource src)
        {
            src = default;
            Explosion boom = ExplosionContext.Current;
            float boomRadius = boom != null ? boom.radius : 0f;

            // 1. 你的陷阱炸的：不管原版把爆炸算在谁头上，都按陷阱算。
            if (boom != null && ExplosionContext.TrapFactionOf(boom) != null)
            {
                src = new DamageSource { trap = true, kind = DamageKind.Blast, radius = boomRadius };
                return true;
            }
            Thing instigator = dinfo.Instigator;
            // 2. 小人：玩家小人（含奴隶、殖民地动物与机械体），或殖民地的囚犯（只用于「反抗」）。
            if (instigator is Pawn p)
            {
                bool player = p.Faction != null && p.Faction.IsPlayer;
                if (!player && !p.IsPrisonerOfColony) return false;
                src = new DamageSource { pawn = p, prisonerAttacker = !player, controller = p,
                                         kind = boom != null ? DamageKind.Blast : DamageKind.Direct, radius = boomRadius };
                return true;
            }
            // 3. 炮塔、迫击炮（子弹直接命中，或炮弹爆炸）。
            if (instigator is Building_Turret turret)
            {
                if (turret.Faction == null || !turret.Faction.IsPlayer) return false;
                src = new DamageSource { turret = turret, controller = turret.GetComp<CompMannable>()?.ManningPawn,
                                         kind = boom != null ? DamageKind.Blast : DamageKind.Direct, radius = boomRadius };
                return true;
            }
            // 4. 尖刺陷阱之类直接以陷阱建筑为来源的伤害。
            if (instigator is Building_Trap trap)
            {
                if (trap.Faction == null || !trap.Faction.IsPlayer) return false;
                src = new DamageSource { trap = true, kind = boom != null ? DamageKind.Blast : DamageKind.Direct, radius = boomRadius };
                return true;
            }
            return false;
        }

        /// <summary>
        /// 判定这一下伤害怎么处理。不归本 mod 管的一律 Normal。
        /// victimThing：小人或建筑。otherFaction：受害者属于其他（非玩家）派系——好感闸门用。
        /// aim：认出来的瞄准目标（给连锁伤害沿用；没认出为 Invalid）。intent：意图判定结果（同派系小人、提前放行的为 Unknown）。
        /// trace：调试日志打开时传入；只有走到「打的是非敌对的人或建筑」才开始写。
        /// </summary>
        public static Verdict Evaluate(Thing victimThing, DamageInfo dinfo, out bool otherFaction, out LocalTargetInfo aim, out Intent intent, StringBuilder trace = null)
        {
            otherFaction = false;
            aim = LocalTargetInfo.Invalid;
            intent = Intent.Unknown;
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            if (s.Off || victimThing == null || victimThing.Destroyed) return Verdict.Normal;
            Pawn victim = victimThing as Pawn;
            Building building = victimThing as Building;
            if (victim != null ? victim.Dead : (building == null || !building.def.useHitPoints)) return Verdict.Normal;
            DamageDef def = dinfo.Def;
            // 处决、屠宰照常；不算暴力的伤害（灭火、采矿之类）本来就不扣好感，也不管。
            if (def == null || def == DamageDefOf.ExecutionCut || !def.ExternalViolenceFor(victimThing)) return Verdict.Normal;
            if (!TryResolveSource(dinfo, out DamageSource src)) return Verdict.Normal;
            Pawn attacker = src.pawn;
            if (dinfo.Instigator == victimThing) return Verdict.Normal;

            Faction player = Faction.OfPlayer;
            Faction vf = victimThing.Faction;
            bool victimCaptive = victim != null && (victim.IsPrisonerOfColony || victim.IsSlaveOfColony);
            // 野生动物、无主建筑、敌对派系：不管。殖民地的囚犯、奴隶即使来自敌对派系，也归「制服」管。
            if (!victimCaptive && (vf == null || vf.HostileTo(player))) return Verdict.Normal;

            // ── 从这里起是「玩家这边打到了非敌对的人或建筑」，调试日志开始记 ──
            if (trace != null) TraceSource(trace, victimThing, dinfo, src);

            bool attackerAbnormal = attacker != null && (src.prisonerAttacker || attacker.IsSlaveOfColony || attacker.InMentalState);
            if (building != null)
            {
                if (attackerAbnormal) { DebugLog.Note(trace, "建筑：失控者/囚犯/奴隶出手，不保护"); return Verdict.Normal; }
            }
            else
            {
                // ── 情景（只对小人）──
                bool attackerBrawling = attacker != null && IsBrawling(attacker), victimBrawling = IsBrawling(victim);
                if ((attackerBrawling || victimBrawling) && vf == player)
                {
                    DebugLog.Note(trace, "情景：斗殴");
                    return s.TrueImmunity || s.brawl == BrawlMode.Immune ? Verdict.Block : Verdict.Reduce;
                }
                bool victimBerserk = victim.InAggroMentalState;
                if (attackerAbnormal)
                {
                    if (vf == player && !victimCaptive && !victimBerserk)
                    {
                        DebugLog.Note(trace, $"情景：反抗（{(src.prisonerAttacker ? "囚犯" : attacker.IsSlaveOfColony ? "奴隶" : "失控者")}打正常殖民者）");
                        if (s.TrueImmunity) return Verdict.Block;
                        return s.rebel == RebelMode.Immune ? Verdict.Block : s.rebel == RebelMode.Reduce ? Verdict.Reduce : Verdict.Normal;
                    }
                    DebugLog.Note(trace, "情景：失控者/囚犯/奴隶出手，不保护");
                    return Verdict.Normal;
                }
                if (victimCaptive || victimBerserk)
                {
                    DebugLog.Note(trace, $"情景：制服（{(victimCaptive ? "囚犯/奴隶" : "暴走者")}）");
                    otherFaction = !victimCaptive && vf != null && !vf.IsPlayer;   // 暴走的访客：减伤后仍过好感闸门
                    return s.TrueImmunity ? Verdict.Block : Verdict.Subdue;
                }
            }

            // ── 态度 ──
            Tier tier = TierOf(vf);
            otherFaction = tier != Tier.Same;
            DebugLog.Note(trace, $"档位={TierName(tier)}{(building != null ? "（建筑）" : "")}{(tier != Tier.Same && vf != null ? $"（好感 {vf.GoodwillWith(player)}）" : "")}");
            if (tier == Tier.Unprotected) return Verdict.Normal;
            if (tier == Tier.Same)
            {
                if (building != null && (!s.protectOwnBuildings || !s.protectSameFaction)) { DebugLog.Note(trace, "防拆家关着"); return Verdict.Normal; }   // Lune's Note (1.1): 设置里自家建筑挂在同派系下面
                if (victim != null && !s.protectSameFaction) { DebugLog.Note(trace, "同派系不保护"); return Verdict.Normal; }
                if (victim != null && !s.includeAnimalsAndMechs && !victim.RaceProps.Humanlike) { DebugLog.Note(trace, "动物/机械体不保护"); return Verdict.Normal; }
                if (victim != null && !s.protectSlaves && victim.IsSlaveOfColony) { DebugLog.Note(trace, "奴隶不保护"); return Verdict.Normal; }
            }
            else if (!s.TierProtected(tier)) { DebugLog.Note(trace, "这一档不保护"); return Verdict.Normal; }

            // ── 意图：同派系的小人不问意图（管教自己人用击倒指令和控伤）；其余看这一下原本瞄的是谁 ──
            if (victim == null || tier != Tier.Same)
            {
                intent = IntentOf(victimThing, dinfo, src, out aim, trace);
                if (intent == Intent.Deliberate) return Verdict.Normal;
            }

            if (s.TrueImmunity) { DebugLog.Note(trace, "真免伤模式"); return Verdict.Block; }

            // ── 概率模式：按伤害类型 ──
            if (attacker != null && !src.prisonerAttacker)
            {
                float spellRadius = SpellAreaProbe.RadiusOf(victimThing, dinfo);
                if (spellRadius >= 0f)
                {
                    src.kind = DamageKind.Spell;
                    if (src.radius <= 0f) src.radius = spellRadius;   // 爆炸本身的半径优先（同样确定）；否则用法术登记的范围半径
                }
            }
            Pawn controller = src.controller;
            // Lune's Note (1.1): 法术不看意识 / 操作，改看施法者智力（见下面 Spell 分支），所以这里跳过法术
            if (controller != null && src.kind != DamageKind.Spell && s.lowCapacityMode == LowCapacityMode.SkipChecks && ShakyHands.LowCapacity(controller))
            {
                DebugLog.Note(trace, "能力过低，跳过检定：" + ShakyHands.Describe(controller, src.kind == DamageKind.Spell));
                return Verdict.Normal;
            }

            switch (src.kind)
            {
                case DamageKind.Blast:
                {
                    BlastMode mode = s.BlastFor(tier);
                    DebugLog.Note(trace, $"爆炸扩散 r={src.radius:0.##} → {(mode == BlastMode.None ? "不处理" : mode == BlastMode.Reduce ? "减伤" : "免伤")}");
                    return mode == BlastMode.Immune ? Verdict.Block : mode == BlastMode.Reduce ? Verdict.Reduce : Verdict.Normal;
                }
                case DamageKind.Spell:
                {
                    if (!s.SpellFor(tier)) { DebugLog.Note(trace, "法术：这一档不处理（设置里法术那一行没勾）"); return Verdict.Normal; }
                    bool shaky = controller != null && !SpellIntelligence.Passes(controller);   // Lune's Note (1.1): 智力不足 = 不掷免伤
                    if (controller != null) DebugLog.Note(trace, SpellIntelligence.Describe(controller));
                    if (src.radius <= 0f) { DebugLog.Note(trace, "法术：没有确定的范围半径 → 减伤"); return Verdict.Reduce; }
                    bool small = src.radius <= s.smallAreaRadius;
                    DebugLog.Note(trace, $"法术：范围半径 {src.radius:0.##} {(small ? "≤" : ">")} {s.smallAreaRadius:0.#}{(shaky ? "，施法者智力不足" : "")}");
                    if (small && !shaky && Roll(s.smallAreaImmuneChance, trace, "小范围免伤")) return Verdict.Block;
                    return Verdict.Reduce;
                }
                default:
                {
                    bool shaky = controller != null && ShakyHands.IsShaky(controller, false);
                    DebugLog.Note(trace, controller == null ? "操控者=无（自动炮塔/陷阱，视为清醒）" : (shaky ? "手抖：" : "清醒：") + ShakyHands.Describe(controller, false));
                    if (shaky) return Verdict.Reduce;
                    return Roll(tier == Tier.Same ? s.steadyChanceSame : s.steadyChanceOther, trace, tier == Tier.Same ? "同派系免伤" : "其他派系免伤") ? Verdict.Block : Verdict.Reduce;
                }
            }
        }

        // ── 意图 ──

        /// <summary>按顺序查这一下原本瞄的是谁，第一个能下结论的说了算；都查不到时按来源兜底。</summary>
        public static Intent IntentOf(Thing victim, DamageInfo dinfo, DamageSource src, out LocalTargetInfo aim, StringBuilder trace)
        {
            Thing attacker = dinfo.Instigator;
            aim = LocalTargetInfo.Invalid;
            Intent intent;

            // Lune's Note: 残留法术看释放那一刻的记录，不看施法者当前任务；没有记录算误伤（和陷阱同理）
            if (LingeringMagic.Is(dinfo, out CastRecord cast))
            {
                bool meant = cast != null && cast.deliberate.Contains(victim);
                if (trace != null) DebugLog.Note(trace, $"意图：残留法术，{(cast != null ? cast.Describe() : "没有释放记录")} → {(meant ? "释放时就冲着受害者 → 故意" : "误伤")}");
                return meant ? Intent.Deliberate : Intent.Accidental;
            }

            // 1. 伤害自带的瞄准目标（子弹、炮弹：射向谁）
            if (dinfo.IntendedTarget != null && Decide(dinfo.IntendedTarget, victim, attacker, "伤害的瞄准目标", ref aim, out intent, trace)) return intent;
            // 2. 爆炸的瞄准目标
            Explosion boom = ExplosionContext.Current;
            if (boom?.intendedTarget != null && Decide(boom.intendedTarget, victim, attacker, "爆炸的瞄准目标", ref aim, out intent, trace)) return intent;
            // 3. Mana 法术的施法目标
            if (src.pawn != null && !src.prisonerAttacker)
            {
                LocalTargetInfo spellAim = SpellAreaProbe.AimOf(victim, dinfo);
                if (spellAim.IsValid && Decide(spellAim, victim, attacker, "法术施法目标", ref aim, out intent, trace)) return intent;
            }
            // 4. 外层伤害（这一下是另一下伤害引发的连锁）：外层判过误伤/故意的直接继承；没判过的看外层打的是谁
            if (DamageContext.Outer(attacker, out Intent outerIntent, out LocalTargetInfo outer))
            {
                if (outerIntent != Intent.Unknown)
                {
                    DebugLog.Note(trace, $"意图：连锁伤害，继承外层那一下的结论 → {(outerIntent == Intent.Accidental ? "误伤" : "故意")}");
                    aim = outer;
                    return outerIntent;
                }
                if (outer.IsValid && Decide(outer, victim, attacker, "外层伤害的目标", ref aim, out intent, trace)) return intent;
            }
            // 5. 炮塔当前目标 / 小人当前任务的目标
            if (src.turret != null)
            {
                LocalTargetInfo t = src.turret.CurrentTarget;
                if (t.IsValid && Decide(t, victim, attacker, "炮塔当前目标", ref aim, out intent, trace)) return intent;
            }
            else if (src.pawn != null)
            {
                Job job = src.pawn.CurJob;
                if (job != null && job.targetA.IsValid && Decide(job.targetA, victim, attacker, "任务目标", ref aim, out intent, trace))
                {
                    // 搬运、清洁这类非攻击任务的目标说明不了「故意打谁」，只有攻击类任务才算故意。
                    if (intent != Intent.Deliberate || IsAttackJob(job)) return intent;
                    DebugLog.Note(trace, "（不是攻击任务，不算故意）");
                    aim = LocalTargetInfo.Invalid;
                }
            }

            // 兜底
            if (src.trap) { DebugLog.Note(trace, "意图：陷阱不会瞄准 → 误伤"); return Intent.Accidental; }
            Thing hostile = CombatCheck.HostileOnMap(victim.MapHeld);
            DebugLog.Note(trace, hostile != null
                ? $"意图：查不到瞄准目标，地图上有敌人（如 {DebugLog.Who(hostile)}）→ 误伤"
                : "意图：查不到瞄准目标，地图上没有敌人 → 视为故意，不保护");
            return hostile != null ? Intent.Accidental : Intent.Deliberate;
        }

        /// <summary>看一个瞄准目标能不能下结论。能下结论返回 true，并把它记为 aim。</summary>
        private static bool Decide(LocalTargetInfo target, Thing victim, Thing attacker, string from, ref LocalTargetInfo aim, out Intent intent, StringBuilder trace)
        {
            intent = Classify(target, victim, attacker, out string why);
            if (trace != null) DebugLog.Note(trace, $"意图：{from}={Describe(target)} → {why}");
            if (intent == Intent.Unknown) return false;
            aim = target;
            return true;
        }

        public static Intent Classify(LocalTargetInfo target, Thing victim, Thing attacker, out string why)
        {
            if (!target.IsValid) { why = "无"; return Intent.Unknown; }
            if (target.HasThing)
            {
                Thing t = target.Thing;
                if (t == victim) { why = "瞄的就是受害者 → 故意"; return Intent.Deliberate; }
                if (t == attacker) { why = "瞄的是自己，说明不了"; return Intent.Unknown; }
                if (!(t is Pawn) && !(t is Building)) { why = "不是攻击对象，说明不了"; return Intent.Unknown; }
                if (t.HostileTo(Faction.OfPlayer) || TierOf(t.Faction) == Tier.Unprotected)
                { why = "敌人/野兽/不受保护的目标 → 误伤"; return Intent.Accidental; }
                if (t is Pawn tp && (tp.IsPrisonerOfColony || tp.IsSlaveOfColony || tp.InAggroMentalState))
                { why = "瞄的是囚犯/奴隶/暴走者 → 误伤"; return Intent.Accidental; }
                why = "瞄的是另一个受保护的目标 → 故意"; return Intent.Deliberate;
            }
            // 瞄的是格子：格子上有敌人 → 误伤；受害者就在那格 → 故意；空地 → 说明不了
            IntVec3 cell = target.Cell;
            Map map = victim.MapHeld;
            if (map != null && cell.InBounds(map))
            {
                List<Thing> things = cell.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                    if (things[i] is Pawn p && p.HostileTo(Faction.OfPlayer)) { why = $"格子上有敌人 {DebugLog.Who(p)} → 误伤"; return Intent.Accidental; }
            }
            if (victim.Spawned && victim.OccupiedRect().Contains(cell)) { why = "受害者就站在那一格 → 故意"; return Intent.Deliberate; }
            why = "地面，说明不了";
            return Intent.Unknown;
        }

        private static bool IsAttackJob(Job job)
        {
            JobDef d = job.def;
            return d == JobDefOf.AttackMelee || d == JobDefOf.AttackStatic || d == JobDefOf.UseVerbOnThing || d == JobDefOf.UseVerbOnThingStatic
                || d == JobDefOf.CastAbilityOnThing || job.verbToUse != null || job.ability != null;
        }

        private static string Describe(LocalTargetInfo t) => t.HasThing ? DebugLog.Who(t.Thing) : (t.IsValid ? "格子" + t.Cell : "无");

        /// <summary>减伤后的伤害量：原伤害 × 比例，最少 1 点（原伤害本来就不到 1 的不加）。</summary>
        public static float ReducedAmount(float amount, float keep)
        {
            if (amount <= 1f) return amount;
            return Mathf.Max(1f, amount * keep);
        }

        public static string TierName(Tier t) => t == Tier.Same ? "同派系" : t == Tier.Ally ? "同盟" : t == Tier.Friendly ? "友好" : t == Tier.Neutral ? "中立" : "不保护";

        /// <summary>和 Rand.Chance 完全同样的规则（≤0 不中、≥1 必中、否则掷一次），只是把掷出的数记进日志。</summary>
        private static bool Roll(float chance, StringBuilder trace, string label)
        {
            if (chance <= 0f) { DebugLog.Note(trace, $"{label} 0% → 未免"); return false; }
            if (chance >= 1f) { DebugLog.Note(trace, $"{label} 100% → 免伤"); return true; }
            float roll = Rand.Value;
            bool pass = roll < chance;
            DebugLog.Note(trace, $"{label} {chance.ToStringPercent()} 掷出 {roll:0.00} → {(pass ? "免伤" : "未免")}");
            return pass;
        }

        private static bool IsBrawling(Pawn p) => p.InMentalState && p.MentalStateDef == MentalStateDefOf.SocialFighting;

        private static void TraceSource(StringBuilder trace, Thing victim, DamageInfo dinfo, DamageSource src)
        {
            Explosion boom = ExplosionContext.Current;
            if (src.pawn != null) DebugLog.Note(trace, (src.prisonerAttacker ? "来源=囚犯 " : "来源=小人 ") + DebugLog.JobOf(src.pawn) + (src.pawn.Drafted ? "（征召中）" : ""));
            else if (src.turret != null) DebugLog.Note(trace, "来源=炮塔 操作员=" + DebugLog.Who(src.controller));
            else DebugLog.Note(trace, "来源=陷阱");
            if (boom != null)
                DebugLog.Note(trace, $"爆炸 r={boom.radius:0.##} 原版算在={DebugLog.Who(boom.instigator)}{(ExplosionContext.TrapFactionOf(boom) != null ? " [玩家陷阱标记]" : "")}");
            if (src.pawn != null && !src.prisonerAttacker)
            {
                string spell = SpellAreaProbe.Explain(victim, dinfo);
                if (spell != null) DebugLog.Note(trace, spell);
            }
        }
    }
}
