// Lune's Note: Hegemony 联动——误伤致死的赔偿协商：账本、金额计算、任务部件、付款结算（0.5.1，2026-12-23）。
// 流程（Lune 定的）：
//   误伤打死了非敌对派系的人 → 原版扣分与 Hegemony 记仇先不算 → 先记账，等这张地图的战斗结束。
//   1.0：战斗结束时来一封选择信（同一场战斗同一派系只来一封，列出全部死者和总额）：
//     立刻赔付（从这张地图的储存区/家园区白银扣，不够的转成任务）/ 推迟（生成外交任务，期限内付清）/ 拒绝（当场扣好感）。
//     放着 1 天不选，按推迟处理。
//   同一派系在协商期间又被误伤打死的，并进同一笔账、累加金额。
//   付清 → 销账，恢复这场战斗里因误伤被扣掉的好感的一部分。
//   逾期 → 扣好感（每死一个人若干），原因记为「杀了成员」，Hegemony 照常记仇——正式变成外交事件。
//   一场战斗误伤打死的人超过上限 → 不协商，直接走扣好感。
// 金额：每人 = min(上限, (保底 + 死者市场价值 × 比例) × 好感系数)；动物与机械体没有保底。
//   好感系数按战斗前的好感：≤0 是「关系差倍率」，50 是 1 倍，100 是「关系好倍率」，中间按直线。所有数都在设置里可调。
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace SaferBuddies.Hegemony
{
    /// <summary>对一个派系的一次赔偿协商。</summary>
    public class CompensationIncident : IExposable
    {
        public Faction faction;
        public List<string> victims = new List<string>();
        public int deaths;              // 人形死者数（算上限用）
        public float owed;
        public float paid;
        public int priorGoodwill;       // 战斗前的好感（算系数用）
        public int lostGoodwill;        // 这场战斗因误伤被扣掉的好感（付清后按比例恢复）
        public int startTick;
        public int deadlineTick;
        public bool escalated;          // 超过上限，已直接扣好感；这段时间里再打死人直接扣，不再开协商
        public int escalatedUntil;
        public Quest quest;
        // 1.0：战斗结束前先挂账，等玩家在选择信里决定
        public bool awaitingChoice;
        public Map map;                 // 死者所在的地图（等这张地图的战斗结束）
        public bool letterSent;
        public int choiceUntil;         // 选择信放到这个时间还没选，按推迟处理

        public int Remaining => Mathf.Max(0, Mathf.CeilToInt(owed - paid));

        public void ExposeData()
        {
            Scribe_References.Look(ref faction, "faction");
            Scribe_Collections.Look(ref victims, "victims", LookMode.Value);
            Scribe_Values.Look(ref deaths, "deaths");
            Scribe_Values.Look(ref owed, "owed");
            Scribe_Values.Look(ref paid, "paid");
            Scribe_Values.Look(ref priorGoodwill, "priorGoodwill");
            Scribe_Values.Look(ref lostGoodwill, "lostGoodwill");
            Scribe_Values.Look(ref startTick, "startTick");
            Scribe_Values.Look(ref deadlineTick, "deadlineTick");
            Scribe_Values.Look(ref escalated, "escalated");
            Scribe_Values.Look(ref escalatedUntil, "escalatedUntil");
            Scribe_References.Look(ref quest, "quest");
            Scribe_Values.Look(ref awaitingChoice, "awaitingChoice");
            if (Scribe.mode == LoadSaveMode.Saving && map != null && !Find.Maps.Contains(map)) map = null;   // 地图没了就不存引用
            Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref letterSent, "letterSent");
            Scribe_Values.Look(ref choiceUntil, "choiceUntil");
            if (victims == null) victims = new List<string>();
        }
    }

    public class CompensationLedger : GameComponent
    {
        private struct Loss { public Faction faction; public int tick; public int amount; }

        private List<CompensationIncident> incidents = new List<CompensationIncident>();
        private readonly List<Loss> recentLosses = new List<Loss>();   // 近期因误伤被扣的好感（不存档：只用来估「战斗前的好感」）
        private const int LossMemoryTicks = GenDate.TicksPerDay;
        private const int EscalationTicks = GenDate.TicksPerDay;
        private const int ChoiceTicks = GenDate.TicksPerDay;          // 选择信放 1 天不选 = 推迟

        public CompensationLedger(Game game) { }

        public static CompensationLedger Instance => Current.Game?.GetComponent<CompensationLedger>();

        private static SaferBuddiesSettings S => SaferBuddiesMod.Settings;

        /// <summary>有没有已经推迟成任务、可以付款的赔偿（界面钩子先看这个，没有就当场退出）。</summary>
        public bool HasOpen { get; private set; }

        /// <summary>已经推迟成任务、可以付款的那一笔（还在等玩家选择的不算）。</summary>
        public CompensationIncident OpenFor(Faction f)
        {
            if (!HasOpen || f == null) return null;
            for (int i = 0; i < incidents.Count; i++)
                if (incidents[i].faction == f && !incidents[i].escalated && !incidents[i].awaitingChoice) return incidents[i];
            return null;
        }

        /// <summary>还在等玩家选择的那一笔。</summary>
        public CompensationIncident PendingFor(Faction f)
        {
            for (int i = 0; i < incidents.Count; i++)
                if (incidents[i].faction == f && incidents[i].awaitingChoice) return incidents[i];
            return null;
        }

        private void RefreshHasOpen() => HasOpen = incidents.Any(i => !i.escalated && !i.awaitingChoice);

        /// <summary>误伤报告用：这个派系的赔偿协商状态（没有就返回 null）。</summary>
        public static string ReportNote(Faction f)
        {
            CompensationLedger ledger = Instance;
            if (ledger == null || f == null) return null;
            CompensationIncident pending = ledger.PendingFor(f);
            if (pending != null) return "SBH_ReportPending".Translate(pending.Remaining);
            CompensationIncident open = ledger.OpenFor(f);
            if (open != null)
                return "SBH_ReportOpen".Translate(open.Remaining, Mathf.Max(0, open.deadlineTick - Find.TickManager.TicksGame).ToStringTicksToPeriod());
            if (ledger.incidents.Any(i => i.faction == f && i.escalated)) return "SBH_ReportBroken".Translate();
            return null;
        }

        // ── 记录 ──

        /// <summary>被判成误伤、闸门放行计分的好感扣分（原因 = SB_FriendlyFire）。</summary>
        public void RecordLoss(Faction faction, int amount)
        {
            if (faction == null || amount <= 0) return;
            int now = Find.TickManager.TicksGame;
            recentLosses.Add(new Loss { faction = faction, tick = now, amount = amount });
            CompensationIncident open = OpenFor(faction);
            if (open != null) open.lostGoodwill += amount;
        }

        private int RecentLoss(Faction faction)
        {
            int now = Find.TickManager.TicksGame, sum = 0;
            recentLosses.RemoveAll(l => now - l.tick > LossMemoryTicks);
            foreach (Loss l in recentLosses) if (l.faction == faction) sum += l.amount;
            return sum;
        }

        /// <summary>误伤打死了一个人（或动物、机械体）。</summary>
        public void RegisterDeath(Faction faction, string name, float marketValue, bool humanlike, LookTargets where, Map map)
        {
            if (faction == null || faction.IsPlayer) return;
            int now = Find.TickManager.TicksGame;

            // 已经协商破裂（或玩家拒绝了）的：这一阵子再打死人直接扣好感
            CompensationIncident broken = incidents.FirstOrDefault(i => i.faction == faction && i.escalated && now < i.escalatedUntil);
            if (broken != null)
            {
                if (humanlike) Penalize(faction, S.compFailGoodwillPerDeath, where);
                return;
            }

            CompensationIncident inc = PendingFor(faction) ?? OpenFor(faction);
            bool fresh = inc == null;
            if (fresh)
            {
                int recent = RecentLoss(faction);
                inc = new CompensationIncident
                {
                    faction = faction,
                    priorGoodwill = Mathf.Clamp(faction.GoodwillWith(Faction.OfPlayer) + recent, -100, 100),
                    lostGoodwill = recent,
                    startTick = now,
                    awaitingChoice = true,
                    map = map,
                };
                incidents.Add(inc);
            }
            float amount = AmountFor(marketValue, humanlike, inc.priorGoodwill);
            inc.owed += amount;
            inc.victims.Add(name);
            if (humanlike) inc.deaths++;

            if (inc.deaths > S.compDeathLimit)
            {
                Escalate(inc, where);
                return;
            }
            if (inc.awaitingChoice)
            {
                if (inc.map == null) inc.map = map;
                if (inc.letterSent) RefreshChoiceText(inc);           // 信已经来了还没选：更新信上的名单和金额
                else FriendlyFireReportTracker.Instance?.Watch(inc.map);   // 等这张地图的战斗结束再来信
                Messages.Message("SBH_MessagePending".Translate(faction.NameColored, name, inc.Remaining), where, MessageTypeDefOf.NegativeEvent);
            }
            else
            {
                Messages.Message("SBH_MessageMore".Translate(faction.NameColored, name, inc.Remaining), where, MessageTypeDefOf.NegativeEvent);
            }
            RefreshHasOpen();
        }

        // ── 选择信（1.0）──

        /// <summary>本体的战斗结束判定（FriendlyFireReportTracker.BattleOver）回调：这张地图上等着的账来信。</summary>
        public void OnBattleOver(Map map)
        {
            foreach (CompensationIncident inc in incidents.ToList())
                if (inc.awaitingChoice && !inc.letterSent && inc.map == map) SendChoice(inc);
        }

        private void SendChoice(CompensationIncident inc)
        {
            inc.letterSent = true;
            inc.choiceUntil = Find.TickManager.TicksGame + ChoiceTicks;
            LetterDef def = DefDatabase<LetterDef>.GetNamedSilentFail("SB_CompensationChoice");
            if (def == null) { Defer(inc, auto: true); return; }
            var letter = (ChoiceLetter_Compensation)LetterMaker.MakeLetter("SBH_LetterLabel".Translate(inc.faction.Name),
                ChoiceText(inc),
                def, inc.map?.Parent != null ? new LookTargets(inc.map.Parent) : null, inc.faction);
            letter.faction = inc.faction;
            letter.StartTimeout(ChoiceTicks);
            Find.LetterStack.ReceiveLetter(letter);
        }

        private static TaggedString ChoiceText(CompensationIncident inc) =>
            "SBH_ChoiceText".Translate(inc.faction.NameColored, inc.victims.ToCommaList(), inc.Remaining, Mathf.RoundToInt(S.compDeadlineDays), RefuseLoss(inc));

        private static void RefreshChoiceText(CompensationIncident inc)
        {
            foreach (ChoiceLetter_Compensation l in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Compensation>())
                if (l.faction == inc.faction) l.Text = ChoiceText(inc);
        }

        public static int RefuseLoss(CompensationIncident inc) => Mathf.Max(1, inc.deaths) * S.compFailGoodwillPerDeath;

        /// <summary>立刻赔付用的白银：死者所在地图（没了就用任意一个家园地图）储存区、家园区里没禁用的，加上殖民者身上的。</summary>
        public static IEnumerable<Thing> SilverOnMap(Map map)
        {
            if (map == null || !Find.Maps.Contains(map)) map = Find.AnyPlayerHomeMap;
            if (map == null) yield break;
            foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.Silver))
                if (!t.IsForbidden(Faction.OfPlayer) && (t.IsInAnyStorage() || map.areaManager.Home[t.Position])) yield return t;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                foreach (Thing t in p.inventory.innerContainer) yield return t;
        }

        /// <summary>立刻赔付：付得清就结案；不够就先付现有的，余下的转成任务。</summary>
        public void ChoosePay(Faction faction)
        {
            CompensationIncident inc = PendingFor(faction);
            if (inc == null) return;
            List<Thing> silver = SilverOnMap(inc.map).ToList();
            int pay = Mathf.Min(Silver.Count(silver), inc.Remaining);
            if (pay <= 0) return;
            Silver.Take(silver, pay);
            inc.paid += pay;
            inc.awaitingChoice = false;
            if (inc.Remaining <= 0) Settle(inc);
            else
            {
                Messages.Message("SBH_MessagePaidPart".Translate(faction.NameColored, pay, inc.Remaining), MessageTypeDefOf.NeutralEvent, false);
                Defer(inc, auto: false);
            }
        }

        /// <summary>推迟：生成外交任务，期限从现在算。auto = 选择信放着没选。</summary>
        public void Defer(CompensationIncident inc, bool auto)
        {
            if (inc == null) return;
            inc.awaitingChoice = false;
            inc.deadlineTick = Find.TickManager.TicksGame + Mathf.RoundToInt(S.compDeadlineDays * GenDate.TicksPerDay);
            if (inc.quest == null) inc.quest = CreateQuest(inc);
            RemoveChoiceLetter(inc.faction);
            RefreshHasOpen();
            Messages.Message((auto ? "SBH_MessageAutoDefer" : "SBH_MessageDefer").Translate(inc.faction.NameColored, inc.Remaining, Mathf.RoundToInt(S.compDeadlineDays)),
                MessageTypeDefOf.NeutralEvent, false);
        }

        public void ChooseDefer(Faction faction) => Defer(PendingFor(faction), auto: false);

        /// <summary>拒绝：当场扣好感（原因「杀了成员」，Hegemony 照常记仇），接下来一段时间里再打死人直接扣。</summary>
        public void ChooseRefuse(Faction faction)
        {
            CompensationIncident inc = PendingFor(faction);
            if (inc == null) return;
            inc.awaitingChoice = false;
            inc.escalated = true;
            inc.escalatedUntil = Find.TickManager.TicksGame + EscalationTicks;
            RefreshHasOpen();
            Penalize(faction, RefuseLoss(inc), null);
        }

        private static void RemoveChoiceLetter(Faction faction)
        {
            foreach (ChoiceLetter_Compensation l in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Compensation>().ToList())
                if (l.faction == faction) Find.LetterStack.RemoveLetter(l);
        }

        public static float AmountFor(float marketValue, bool humanlike, int priorGoodwill)
        {
            float raw = (humanlike ? S.compBasePerPawn : 0f) + Mathf.Max(0f, marketValue) * S.compMarketPercent;
            return Mathf.Min(S.compCapPerPawn, raw * GoodwillFactor(priorGoodwill));
        }

        public static float GoodwillFactor(int goodwill)
        {
            if (goodwill <= 0) return S.compFactorHostile;
            if (goodwill <= 50) return Mathf.Lerp(S.compFactorHostile, 1f, goodwill / 50f);
            return Mathf.Lerp(1f, S.compFactorFriendly, (goodwill - 50) / 50f);
        }

        // ── 结算 ──

        /// <summary>付一笔钱，返回实际收下的数（不会超过还欠的）。付清就结案。</summary>
        public int Pay(Faction faction, int available)
        {
            CompensationIncident inc = OpenFor(faction);
            if (inc == null || available <= 0) return 0;
            int pay = Mathf.Min(available, inc.Remaining);
            inc.paid += pay;
            if (inc.Remaining <= 0) Settle(inc);
            else Messages.Message("SBH_MessagePaidPart".Translate(faction.NameColored, pay, inc.Remaining), MessageTypeDefOf.NeutralEvent, false);
            return pay;
        }

        private void Settle(CompensationIncident inc)
        {
            incidents.Remove(inc);
            RefreshHasOpen();
            int restore = Mathf.RoundToInt(inc.lostGoodwill * S.compRestorePercent);
            if (restore > 0) Faction.OfPlayer.TryAffectGoodwillWith(inc.faction, restore, canSendMessage: false, canSendHostilityLetter: false);
            EndQuest(inc, QuestEndOutcome.Success);
            Find.LetterStack.ReceiveLetter("SBH_SettledLabel".Translate(inc.faction.Name),
                "SBH_SettledText".Translate(inc.faction.NameColored, Mathf.RoundToInt(inc.paid), restore), LetterDefOf.PositiveEvent, null, inc.faction);
        }

        private void Fail(CompensationIncident inc)
        {
            incidents.Remove(inc);
            RefreshHasOpen();
            int loss = Mathf.Max(1, inc.deaths) * S.compFailGoodwillPerDeath;
            EndQuest(inc, QuestEndOutcome.Fail);
            Find.LetterStack.ReceiveLetter("SBH_FailedLabel".Translate(inc.faction.Name),
                "SBH_FailedText".Translate(inc.faction.NameColored, loss), LetterDefOf.NegativeEvent, null, inc.faction);
            Penalize(inc.faction, loss, null);
        }

        /// <summary>超过上限：不协商，直接扣好感（已付的部分不退）。</summary>
        private void Escalate(CompensationIncident inc, LookTargets where)
        {
            inc.awaitingChoice = false;
            RemoveChoiceLetter(inc.faction);
            inc.escalated = true;
            inc.escalatedUntil = Find.TickManager.TicksGame + EscalationTicks;
            RefreshHasOpen();
            int loss = inc.deaths * S.compFailGoodwillPerDeath;
            EndQuest(inc, QuestEndOutcome.Fail);
            Find.LetterStack.ReceiveLetter("SBH_EscalatedLabel".Translate(inc.faction.Name),
                "SBH_EscalatedText".Translate(inc.faction.NameColored, inc.deaths, loss), LetterDefOf.ThreatSmall, where, inc.faction);
            Penalize(inc.faction, loss, where);
        }

        /// <summary>扣好感，原因记为「杀了成员」：Hegemony 会照常记仇（平民伤亡）。</summary>
        private static void Penalize(Faction faction, int loss, LookTargets where)
        {
            if (loss <= 0 || faction == null || faction.defeated) return;
            Faction.OfPlayer.TryAffectGoodwillWith(faction, -loss, canSendMessage: true, canSendHostilityLetter: true, HistoryEventDefOf.MemberKilled);
        }

        private static void EndQuest(CompensationIncident inc, QuestEndOutcome outcome)
        {
            if (inc.quest != null && !inc.quest.Historical) inc.quest.End(outcome, sendLetter: false);
            inc.quest = null;
        }

        private static Quest CreateQuest(CompensationIncident inc)
        {
            QuestScriptDef root = DefDatabase<QuestScriptDef>.GetNamedSilentFail("SB_CompensationQuest");
            if (root == null) return null;
            Quest quest = Quest.MakeRaw();
            quest.root = root;
            quest.name = "SBH_QuestName".Translate(inc.faction.Name);
            quest.description = "SBH_QuestDesc".Translate(inc.faction.NameColored);
            quest.AddPart(new QuestPart_Compensation { faction = inc.faction, inSignalEnable = quest.InitiateSignal });
            Find.QuestManager.Add(quest);
            quest.Accept(null);
            return quest;
        }

        // ── 每 250 tick：到期、协商破裂的冷却、派系没了 ──

        public override void GameComponentTick()
        {
            if (incidents.Count == 0 || Find.TickManager.TicksGame % 250 != 0) return;
            int now = Find.TickManager.TicksGame;
            foreach (CompensationIncident inc in incidents.ToList())
            {
                // 派系没了（被消灭，或临时派系被移除）：安静结案
                if (inc.faction == null || inc.faction.defeated || !Find.FactionManager.AllFactionsListForReading.Contains(inc.faction))
                {
                    incidents.Remove(inc);
                    RemoveChoiceLetter(inc.faction);
                    if (inc.quest != null && !inc.quest.Historical) inc.quest.End(QuestEndOutcome.InvalidPreAcceptance, sendLetter: false);
                    continue;
                }
                if (inc.escalated) { if (now >= inc.escalatedUntil) incidents.Remove(inc); continue; }
                if (inc.awaitingChoice)
                {
                    // 地图没了（远行队离开、据点关闭）就不等战斗结束了；选择信放够 1 天按推迟
                    if (!inc.letterSent) { if (inc.map == null || !Find.Maps.Contains(inc.map)) SendChoice(inc); }
                    else if (now >= inc.choiceUntil) Defer(inc, auto: true);
                    continue;
                }
                if (now >= inc.deadlineTick) Fail(inc);
            }
            RefreshHasOpen();
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref incidents, "compensationIncidents", LookMode.Deep);
            if (incidents == null) incidents = new List<CompensationIncident>();
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { incidents.RemoveAll(i => i?.faction == null); RefreshHasOpen(); }
        }
    }

    /// <summary>任务面板里显示的部分：应付多少、已付多少、剩几天、去哪付。结算由账本处理。</summary>
    public class QuestPart_Compensation : QuestPartActivable
    {
        public Faction faction;

        private CompensationIncident Incident => CompensationLedger.Instance?.OpenFor(faction);

        public override IEnumerable<Faction> InvolvedFactions { get { if (faction != null) yield return faction; } }

        public override string DescriptionPart
        {
            get
            {
                CompensationIncident inc = Incident;
                if (inc == null) return null;
                return "SBH_QuestStatus".Translate(Mathf.RoundToInt(inc.owed), Mathf.RoundToInt(inc.paid), inc.Remaining, inc.victims.ToCommaList());
            }
        }

        public override string ExpiryInfoPart
        {
            get
            {
                CompensationIncident inc = Incident;
                if (inc == null) return null;
                return "SBH_QuestExpiry".Translate(Mathf.Max(0, inc.deadlineTick - Find.TickManager.TicksGame).ToStringTicksToPeriod());
            }
        }

        public override AlertReport AlertReport => Incident != null ? AlertReport.Active : AlertReport.Inactive;

        public override string AlertLabel
        {
            get
            {
                CompensationIncident inc = Incident;
                return inc == null ? null : "SBH_AlertLabel".Translate(faction.Name, inc.Remaining);
            }
        }

        public override string AlertExplanation
        {
            get
            {
                CompensationIncident inc = Incident;
                return inc == null ? null : "SBH_AlertText".Translate(faction.NameColored, inc.Remaining, Mathf.Max(0, inc.deadlineTick - Find.TickManager.TicksGame).ToStringTicksToPeriod());
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "faction");
        }
    }

    /// <summary>1.0：战斗结束后的赔偿选择信——立刻赔付 / 推迟（外交任务）/ 拒绝（扣好感），或稍后再决定。</summary>
    public class ChoiceLetter_Compensation : ChoiceLetter
    {
        public Faction faction;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                CompensationLedger ledger = CompensationLedger.Instance;
                CompensationIncident inc = ledger?.PendingFor(faction);
                if (inc == null) { yield return Option_Close; yield break; }   // 已经处理过（或协商破裂）

                int available = Silver.Count(CompensationLedger.SilverOnMap(inc.map));
                var pay = new DiaOption(available >= inc.Remaining
                    ? "SBH_ChoicePay".Translate(inc.Remaining, available)
                    : "SBH_ChoicePayPart".Translate(inc.Remaining, available))
                {
                    action = () => { ledger.ChoosePay(faction); Find.LetterStack.RemoveLetter(this); },
                    resolveTree = true,
                };
                if (available <= 0) pay.Disable("SBH_NoSilver".Translate());
                yield return pay;

                yield return new DiaOption("SBH_ChoiceDefer".Translate(Mathf.RoundToInt(SaferBuddiesMod.Settings.compDeadlineDays)))
                {
                    action = () => { ledger.ChooseDefer(faction); Find.LetterStack.RemoveLetter(this); },
                    resolveTree = true,
                };
                yield return new DiaOption("SBH_ChoiceRefuse".Translate(CompensationLedger.RefuseLoss(inc)))
                {
                    action = () => { ledger.ChooseRefuse(faction); Find.LetterStack.RemoveLetter(this); },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "faction");
        }
    }

    /// <summary>付款：从一组东西里数白银、扣白银。</summary>
    public static class Silver
    {
        public static int Count(IEnumerable<Thing> things) => things.Where(t => t != null && t.def == ThingDefOf.Silver && !t.Destroyed).Sum(t => t.stackCount);

        public static void Take(IEnumerable<Thing> things, int amount)
        {
            foreach (Thing t in things.Where(t => t != null && t.def == ThingDefOf.Silver && !t.Destroyed).ToList())
            {
                if (amount <= 0) break;
                int n = Mathf.Min(amount, t.stackCount);
                amount -= n;
                if (n >= t.stackCount) t.Destroy();
                else t.SplitOff(n).Destroy();
            }
        }

        /// <summary>按现有白银付款：数 → 付 → 扣，返回付了多少。</summary>
        public static int PayFrom(Faction faction, IEnumerable<Thing> things)
        {
            List<Thing> list = things.ToList();
            int paid = CompensationLedger.Instance?.Pay(faction, Count(list)) ?? 0;
            if (paid > 0) Take(list, paid);
            return paid;
        }
    }
}
