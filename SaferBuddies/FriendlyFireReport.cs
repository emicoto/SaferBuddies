// Lune's Note: 误伤报告（0.5.2，2026-12-23）。战斗结束后发一封信，汇总这张地图上我方对友军（其他非敌对派系）的误伤。
// 格式（Lune 定的）：
//   开头：误伤总次数（其中完全挡下几次），伤害合计 原伤害 → 实际受到的伤害。
//   攻击来源：只列来源，按类别（武器 / 炸弹 / 陷阱 / 炮塔 / 道具 / 法术），带次数，不写伤害。
//   伤员：每个人（建筑按种类合并）最终受到多少伤害、误伤几次、挡下几次、有没有死。
//   好感：这场战斗里每个派系因误伤扣掉的好感、缓冲期挡掉了几次；联动模块（Hegemony）补上赔偿协商的状态。
// 什么时候发（Lune 定的）：这张地图上
//   · 没有活着、在威胁玩家的敌人（只是被标成敌对、但没在攻击的野生动物不算；捕猎的只在猎物有阵营时才算）；
//   · 没有还在进行的带伤害效果：飞行中的抛射物（子弹、炮弹）、正在结算的爆炸、正在瞄准/吟唱的攻击（原版的预热姿态，含技能与异能）、
//     Mana 的延迟结算 / 飞行中 / 持续光束 / 吟唱中的法术（由兼容模块提供）；
//   · 距最后一次误伤过了半个游戏小时（1250 tick）。
//   保险：除敌人以外的这些「效果」，在最后一次误伤一整天后不再阻挡（防止某个 mod 留着一直不消失的抛射物，报告永远发不出来）。
// 全部被挡下、零伤害的也发（只要有误伤）。
// 开销：只在「玩家这边误伤友军」的那一下记一笔；有未发的报告时每 250 tick 查一次战斗是否结束，没有就什么都不做。
// 报告不存档：战斗中途读档，那一场的报告就没了。
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SaferBuddies
{
    public enum ReportCategory { Weapon, Bomb, Trap, Turret, Item, Spell }

    public class FriendlyFireReport
    {
        public class SourceEntry { public ReportCategory category; public string label; public int hits; }

        public class VictimEntry
        {
            public string label;
            public int hits, blocked;
            public float dealt;
            public bool died;       // 小人死亡 / 建筑被摧毁
            public bool building;
        }

        public readonly Map map;
        public int lastHitTick;
        public int hits, blocked;
        public float raw, dealt;
        public readonly List<SourceEntry> sources = new List<SourceEntry>();
        public readonly Dictionary<object, VictimEntry> victims = new Dictionary<object, VictimEntry>();
        public readonly List<object> victimOrder = new List<object>();
        public readonly Dictionary<Faction, int> goodwillLost = new Dictionary<Faction, int>();
        public readonly Dictionary<Faction, int> suppressed = new Dictionary<Faction, int>();
        public readonly List<Faction> factions = new List<Faction>();
        public readonly Dictionary<object, HashSet<int>> buildingIds = new Dictionary<object, HashSet<int>>();   // 同一种建筑被误伤到的座数

        public FriendlyFireReport(Map map) { this.map = map; }

        /// <summary>联动模块补充的派系状态（如 Hegemony 联动的赔偿协商）。返回 null 就不加。</summary>
        public static System.Func<Faction, string> factionNote;

        public void AddFaction(Faction f)
        {
            if (f != null && !factions.Contains(f)) factions.Add(f);
        }

        public string Build()
        {
            var sb = new StringBuilder();
            sb.AppendLine("SB_ReportIntro".Translate(hits, blocked, raw.ToString("0.#"), dealt.ToString("0.#")));
            sb.AppendLine();
            sb.AppendLine("SB_ReportSources".Translate());
            foreach (ReportCategory cat in System.Enum.GetValues(typeof(ReportCategory)))
            {
                var list = sources.Where(x => x.category == cat).ToList();
                if (list.Count == 0) continue;
                string items = string.Join("SB_ReportSep".Translate(), list.Select(x => "SB_ReportSourceItem".Translate(x.label, x.hits).ToString()));
                sb.AppendLine("- " + "SB_ReportCatLine".Translate(("SB_ReportCat_" + cat).Translate(), items));
            }
            sb.AppendLine();
            sb.AppendLine("SB_ReportVictims".Translate());
            foreach (object key in victimOrder)
            {
                VictimEntry v = victims[key];
                string line = v.blocked > 0
                    ? "SB_ReportVictimBlocked".Translate(v.label, v.dealt.ToString("0.#"), v.hits, v.blocked)
                    : "SB_ReportVictim".Translate(v.label, v.dealt.ToString("0.#"), v.hits);
                if (v.died) line += (v.building ? "SB_ReportDestroyed" : "SB_ReportDied").Translate();
                sb.AppendLine("- " + line);
            }
            sb.AppendLine();
            sb.AppendLine("SB_ReportGoodwill".Translate());
            foreach (Faction f in factions)
            {
                goodwillLost.TryGetValue(f, out int lost);
                suppressed.TryGetValue(f, out int sup);
                string line = "SB_ReportCatLine".Translate(f.Name, lost > 0 ? "-" + lost : "SB_ReportNoLoss".Translate().ToString());
                if (sup > 0) line += "SB_ReportSuppressed".Translate(sup);
                string note = null;
                try { note = factionNote?.Invoke(f); } catch { }
                if (!note.NullOrEmpty()) line += "SB_ReportNoteSep".Translate() + note;
                sb.AppendLine("- " + line);
            }
            return sb.ToString().TrimEnd();
        }
    }

    public class FriendlyFireReportTracker : GameComponent
    {
        private readonly Dictionary<Map, FriendlyFireReport> reports = new Dictionary<Map, FriendlyFireReport>();
        private const int QuietTicks = GenDate.TicksPerHour / 2;   // 最后一次误伤后半个游戏小时
        private const int EffectsGiveUpTicks = GenDate.TicksPerDay;

        public FriendlyFireReportTracker(Game game) { }

        public static FriendlyFireReportTracker Instance => Current.Game?.GetComponent<FriendlyFireReportTracker>();

        public static bool Enabled => SaferBuddiesMod.Settings.friendlyFireReport;

        private FriendlyFireReport For(Map map)
        {
            if (!reports.TryGetValue(map, out FriendlyFireReport r)) reports[map] = r = new FriendlyFireReport(map);
            return r;
        }

        /// <summary>记一下误伤。blocked = 完全挡下；dealt 由补丁在结算后补上（AddDealt）。</summary>
        public FriendlyFireReport.VictimEntry RecordHit(Thing victim, DamageInfo dinfo, float raw, bool blocked)
        {
            Map map = victim.MapHeld;
            if (map == null) return null;
            FriendlyFireReport r = For(map);
            r.lastHitTick = Find.TickManager.TicksGame;
            r.hits++;
            r.raw += raw;
            if (blocked) r.blocked++;
            r.AddFaction(victim.Faction);

            SourceOf(victim, dinfo, out ReportCategory cat, out string label);
            FriendlyFireReport.SourceEntry src = r.sources.FirstOrDefault(x => x.category == cat && x.label == label);
            if (src == null) r.sources.Add(src = new FriendlyFireReport.SourceEntry { category = cat, label = label });
            src.hits++;

            // 小人一人一行；建筑按「派系 + 种类」合并
            object key = victim is Pawn ? (object)victim : (victim.Faction, victim.def);
            if (!r.victims.TryGetValue(key, out FriendlyFireReport.VictimEntry v))
            {
                r.victims[key] = v = new FriendlyFireReport.VictimEntry();
                r.victimOrder.Add(key);
            }
            v.hits++;
            if (blocked) v.blocked++;
            string faction = victim.Faction?.Name ?? "?";
            if (victim is Pawn p) v.label = "SB_ReportWho".Translate(faction, p.LabelShort);
            else
            {
                v.building = true;
                if (!r.buildingIds.TryGetValue(key, out HashSet<int> ids)) r.buildingIds[key] = ids = new HashSet<int>();
                ids.Add(victim.thingIDNumber);
                string name = victim.def.LabelCap;
                v.label = "SB_ReportWho".Translate(faction, ids.Count > 1 ? name + " ×" + ids.Count : name);
            }
            return v;
        }

        /// <summary>Lune's Note (1.0)：某地图战斗结束（报告开关关着也照样判定）。Hegemony 联动在这里弹赔偿选择信。</summary>
        public static event System.Action<Map> BattleOver;

        /// <summary>Lune's Note (1.0)：让这张地图进入「等战斗结束」的状态，不计入报告（报告关着也能用）。</summary>
        public void Watch(Map map)
        {
            if (map == null) return;
            FriendlyFireReport r = For(map);
            r.lastHitTick = Mathf.Max(r.lastHitTick, Find.TickManager.TicksGame);
        }

        public void AddDealt(Map map, FriendlyFireReport.VictimEntry v, float dealt, bool died)
        {
            if (v == null || map == null || !reports.TryGetValue(map, out FriendlyFireReport r)) return;
            v.dealt += dealt;
            r.dealt += dealt;
            if (died) v.died = true;
        }

        public void NoteGoodwill(Faction f, int lost)
        {
            if (f == null || lost <= 0) return;
            foreach (FriendlyFireReport r in reports.Values)
                if (r.factions.Contains(f)) { r.goodwillLost.TryGetValue(f, out int n); r.goodwillLost[f] = n + lost; }
        }

        public void NoteSuppressed(Thing victim)
        {
            Map map = victim.MapHeld;
            Faction f = victim.Faction;
            if (map == null || f == null || !reports.TryGetValue(map, out FriendlyFireReport r)) return;
            r.suppressed.TryGetValue(f, out int n);
            r.suppressed[f] = n + 1;
        }

        public override void GameComponentTick()
        {
            if (reports.Count == 0 || Find.TickManager.TicksGame % 250 != 0) return;
            int now = Find.TickManager.TicksGame;
            foreach (FriendlyFireReport r in reports.Values.ToList())
            {
                if (r.map == null || !Find.Maps.Contains(r.map)) { Drop(r); continue; }
                int quiet = now - r.lastHitTick;
                if (quiet < QuietTicks || EnemyActive(r.map) || (quiet < EffectsGiveUpTicks && EffectsRunning(r.map))) continue;
                Send(r);
                Drop(r);
                BattleOver?.Invoke(r.map);
            }
        }

        private void Drop(FriendlyFireReport r) => reports.Remove(r.map);

        // ── 战斗是否结束（只在有未发的报告时、每 250 tick 查一次）──

        /// <summary>有没有活着、在威胁玩家的敌人。只是被标成敌对、但没在攻击的野生动物不算。</summary>
        private static bool EnemyActive(Map map)
        {
            foreach (IAttackTarget t in map.attackTargetsCache.TargetsHostileToFaction(Faction.OfPlayer))
            {
                Thing th = t.Thing;
                if (th == null || !th.Spawned || !GenHostility.IsActiveThreatTo(t, Faction.OfPlayer)) continue;
                if (th is Pawn p && p.Faction == null && p.RaceProps.Animal && !AnimalAttacking(p)) continue;
                return true;
            }
            return false;
        }

        /// <summary>野生动物算不算在打仗：暴走、近战/射击，或者在捕猎有阵营的猎物（殖民者、友军、谁家的牲口）。
        /// 追野兔野鹿的不算。猎物就是当前工作的目标，读一个字段，不做搜索。</summary>
        private static bool AnimalAttacking(Pawn p)
        {
            if (p.InAggroMentalState) return true;
            Job job = p.CurJob;
            if (job == null) return false;
            if (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic) return true;
            return job.def == JobDefOf.PredatorHunt && job.targetA.Thing is Pawn prey && prey.Faction != null;
        }

        /// <summary>还有没有进行中的带伤害效果：抛射物、爆炸、正在预热的攻击（含技能、异能）、Mana 法术。</summary>
        private static bool EffectsRunning(Map map)
        {
            if (map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Count > 0) return true;
            if (map.listerThings.ThingsOfDef(ThingDefOf.Explosion).Count > 0) return true;
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
                if (pawns[i].stances?.curStance is Stance_Warmup && !pawns[i].Downed) return true;
            return SpellAreaProbe.BusyOn(map);
        }

        private static void Send(FriendlyFireReport r)
        {
            if (!Enabled || r.hits == 0) return;
            string where = r.map.Parent?.LabelCap ?? r.map.ToString();
            Find.LetterStack.ReceiveLetter("SB_ReportLabel".Translate(where), r.Build(), LetterDefOf.NeutralEvent, new LookTargets(r.map.Parent));
        }

        // ── 来源分类 ──

        public static void SourceOf(Thing victim, DamageInfo dinfo, out ReportCategory cat, out string label)
        {
            Thing instigator = dinfo.Instigator;
            Explosion boom = ExplosionContext.Current;
            string who = instigator is Pawn ip ? ip.LabelShort : instigator?.LabelShort ?? "?";
            // 陷阱
            if ((boom != null && ExplosionContext.TrapFactionOf(boom) != null) || instigator is Building_Trap)
            {
                cat = ReportCategory.Trap;
                label = instigator is Building_Trap ? instigator.LabelShort : (boom?.weapon?.LabelCap.ToString() ?? "SB_ReportCat_Trap".Translate().ToString());
                return;
            }
            // 炮塔、迫击炮
            if (instigator is Building_Turret)
            {
                cat = ReportCategory.Turret;
                label = instigator.LabelShort;
                return;
            }
            // 法术
            string spell = instigator is Pawn ? SpellAreaProbe.LabelOf(victim, dinfo) : null;
            if (spell != null)
            {
                cat = ReportCategory.Spell;
                label = who + " · " + spell;
                return;
            }
            ThingDef weapon = dinfo.Weapon ?? boom?.weapon;
            // 彩蛋投掷物、不是武器的物品 → 道具
            if (weapon != null && (EasterEggs.IsEffectOnly(dinfo.Def) || !weapon.IsWeapon))
            {
                cat = ReportCategory.Item;
                label = who + " · " + weapon.LabelCap;
                return;
            }
            // 爆炸 → 炸弹
            if (boom != null)
            {
                cat = ReportCategory.Bomb;
                label = who + " · " + (weapon?.LabelCap.ToString() ?? boom.damType?.LabelCap.ToString() ?? "?");
                return;
            }
            cat = ReportCategory.Weapon;
            label = who + " · " + (weapon != null ? weapon.LabelCap.ToString() : "SB_ReportUnarmed".Translate().ToString());
        }
    }
}
