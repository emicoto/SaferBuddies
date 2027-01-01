// Lune's Note: mod 入口、Harmony 启动、设置界面（1.1 按 Lune 的新稿排列）。两栏：
//   左：模式 / 保护谁 / 误伤还是故意 / 特殊情境 / 减伤还是免伤
//   右：减伤 / 爆炸扩散 / 好感 / Mana 法术 / Hegemony 赔偿 / 击倒 / 控伤模式 / 流弹 / 调试
// 真免伤模式隐藏概率专用的设置并显示说明；全关模式只留击倒、控伤、流弹、调试。所有显示文字走 Keyed 翻译（SB_ 前缀）。
using HarmonyLib;
using UnityEngine;
using Verse;

namespace SaferBuddies
{
    public class SaferBuddiesMod : Mod
    {
        public const string HarmonyId = "Lune.saferbuddies";
        public static SaferBuddiesSettings Settings;

        private static readonly Color NoteColor = new Color(0.62f, 0.66f, 0.70f);
        private static readonly Color WarnColor = new Color(0.88f, 0.69f, 0.44f);
        private static readonly Color SegOn = new Color(0.30f, 0.45f, 0.58f);
        private static readonly Color SegOff = new Color(0.16f, 0.17f, 0.19f);

        private static readonly BlastMode[] BlastModes = { BlastMode.None, BlastMode.Reduce, BlastMode.Immune };
        private static readonly string[] BlastKeys = { "SB_OptNone", "SB_OptReduce", "SB_OptImmune" };
        private static readonly BrawlMode[] BrawlModes = { BrawlMode.Reduce, BrawlMode.Immune };
        private static readonly string[] BrawlKeys = { "SB_OptReduce", "SB_OptImmune" };
        private static readonly RebelMode[] RebelModes = { RebelMode.Off, RebelMode.Reduce, RebelMode.Immune };
        private static readonly string[] RebelKeys = { "SB_OptOff", "SB_OptReduce", "SB_OptImmune" };

        private Vector2 scroll;
        private float viewHeight = 900f;

        public SaferBuddiesMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<SaferBuddiesSettings>();
            new Harmony(HarmonyId).PatchAll(typeof(SaferBuddiesMod).Assembly);
        }

        public override string SettingsCategory() => "SB_ModName".Translate();

        public override void DoSettingsWindowContents(Rect inRect)
        {
            SaferBuddiesSettings s = Settings;
            bool on = !s.Off, prob = s.mode == ProtectionMode.Probabilistic;
            Rect view = new Rect(0f, 0f, inRect.width - 20f, viewHeight);
            Widgets.BeginScrollView(inRect, ref scroll, view);
            // Lune's Note: 关掉自动换栏，只用下面手动的 NewColumn 分左右两栏。
            // 否则内容超过滚动区高度时 Listing 会自己换栏，量到的栏高只剩换栏后的一截，滚动区一帧比一帧矮，最后整页塌掉。
            var list = new Listing_Standard { ColumnWidth = (view.width - 17f) / 2f, maxOneColumn = true };
            list.Begin(view);

            // ══ 左栏 ══
            Header(list, "SB_ModeHeader", first: true);
            if (list.RadioButton("SB_ModeTrue".Translate(), s.mode == ProtectionMode.TrueImmunity)) s.mode = ProtectionMode.TrueImmunity;
            Note(list, "SB_ModeTrueTip");
            if (list.RadioButton("SB_ModeProb".Translate(), s.mode == ProtectionMode.Probabilistic)) s.mode = ProtectionMode.Probabilistic;
            Note(list, "SB_ModeProbTip");
            if (list.RadioButton("SB_ModeOff".Translate(), s.mode == ProtectionMode.Off)) s.mode = ProtectionMode.Off;
            Note(list, "SB_ModeOffTip");

            if (on)
            {
                // Lune's Note (1.1): 分区与条目按 Lune 的新稿：保护谁 / 误伤还是故意 / 特殊情境 / 减伤还是免伤
                Header(list, "SB_WhoHeader");
                list.CheckboxLabeled("SB_ProtectSameFaction".Translate(), ref s.protectSameFaction, "SB_ProtectSameFactionTip".Translate());
                if (s.protectSameFaction)
                {
                    list.CheckboxLabeled("    " + "SB_ProtectSlaves".Translate(), ref s.protectSlaves);
                    list.CheckboxLabeled("    " + "SB_IncludeAnimalsAndMechs".Translate(), ref s.includeAnimalsAndMechs);
                    list.CheckboxLabeled("    " + "SB_ProtectOwnBuildings".Translate(), ref s.protectOwnBuildings, "SB_ProtectOwnBuildingsTip".Translate());
                }
                list.Gap(6f);
                TierHeader(list);
                TierRow(list, "SB_TierAlly", "SB_TierAllyTip", ref s.allyProtect);
                TierRow(list, "SB_TierFriendly", "SB_TierFriendlyTip", ref s.friendlyProtect);
                TierRow(list, "SB_TierNeutral", "SB_TierNeutralTip", ref s.neutralProtect);
                Note(list, "SB_TierNote");

                Header(list, "SB_IntentHeader");
                Note(list, "SB_IntentNote");

                Header(list, "SB_SituationHeader");
                if (prob)
                {
                    s.brawl = Segmented(list, "SB_Brawl", s.brawl, BrawlModes, BrawlKeys);
                    s.rebel = Segmented(list, "SB_Rebel", s.rebel, RebelModes, RebelKeys, "SB_RebelTip");
                    s.subdueKeep = Percent(list, "SB_SubdueKeep", s.subdueKeep, 0.05f, 1f, 0.05f);
                    Note(list, "SB_SubdueTip");
                }
                else Note(list, "SB_SituationTrueNote");
            }

            if (prob)
            {
                Header(list, "SB_SteadyHeader");
                s.steadyChanceSame = Percent(list, "SB_SteadyChanceSame", s.steadyChanceSame, 0f, 1f, 0.05f);
                s.steadyChanceOther = Percent(list, "SB_SteadyChanceOther", s.steadyChanceOther, 0f, 1f, 0.05f);
                Note(list, "SB_SteadyTip");
                list.CheckboxLabeled("SB_ShakyTraits".Translate(), ref s.shakyTraits, "SB_ShakyTraitsTip".Translate());
                if (s.shakyTraits) list.Label(("    " + "SB_DetectedTraits".Translate(ShakyHands.DetectedTraitLabels())).Colorize(NoteColor));
                list.Gap(4f);
                list.Label("SB_LowCapacityHeader".Translate(), -1f, "SB_LowCapacityTip".Translate());
                if (list.RadioButton("SB_LowCapacityShaky".Translate(), s.lowCapacityMode == LowCapacityMode.Shaky, 16f)) s.lowCapacityMode = LowCapacityMode.Shaky;
                if (list.RadioButton("SB_LowCapacitySkip".Translate(), s.lowCapacityMode == LowCapacityMode.SkipChecks, 16f)) s.lowCapacityMode = LowCapacityMode.SkipChecks;
                if (list.RadioButton("SB_LowCapacityIgnore".Translate(), s.lowCapacityMode == LowCapacityMode.Ignore, 16f)) s.lowCapacityMode = LowCapacityMode.Ignore;
                if (s.lowCapacityMode != LowCapacityMode.Ignore)
                {
                    s.shakyMinConsciousness = Percent(list, "SB_MinConsciousness", s.shakyMinConsciousness, 0f, 1f, 0.05f);
                    s.shakyMinManipulation = Percent(list, "SB_MinManipulation", s.shakyMinManipulation, 0f, 1f, 0.05f);
                }
            }
            float leftHeight = list.CurHeight;

            // ══ 右栏 ══
            list.NewColumn();
            bool firstRight = true;
            if (prob)
            {
                Header(list, "SB_ReduceHeader", first: true);
                s.reducePercent = Percent(list, "SB_ReducePercent", s.reducePercent, 0.01f, 0.30f, 0.01f);
                Note(list, "SB_ReduceTip");

                Header(list, "SB_BlastHeader");
                s.blastSame = Segmented(list, "SB_TierSame", s.blastSame, BlastModes, BlastKeys);
                s.blastAlly = Segmented(list, "SB_TierAlly", s.blastAlly, BlastModes, BlastKeys);
                s.blastFriendly = Segmented(list, "SB_TierFriendly", s.blastFriendly, BlastModes, BlastKeys);
                s.blastNeutral = Segmented(list, "SB_TierNeutral", s.blastNeutral, BlastModes, BlastKeys);
                list.CheckboxLabeled("SB_TrapsNoSpring".Translate(), ref s.trapsNoSpring, "SB_TrapsNoSpringTip".Translate());
                Note(list, "SB_BlastTip");
                firstRight = false;
            }
            else if (s.TrueImmunity)
            {
                Header(list, "SB_TrueNoteHeader", first: true);
                Note(list, "SB_TrueNote");
                list.Label("SB_TrueWarn".Translate().Colorize(WarnColor));
                list.Gap(4f);
                list.CheckboxLabeled("SB_TrapsNoSpring".Translate(), ref s.trapsNoSpring, "SB_TrapsNoSpringTip".Translate());
                firstRight = false;
            }
            else
            {
                Header(list, "SB_OffNoteHeader", first: true);
                Note(list, "SB_OffNote");
                firstRight = false;
            }

            if (on)
            {
                Header(list, "SB_GoodwillHeader", firstRight);
                if (list.RadioButton("SB_GoodwillWindow".Translate(), s.goodwillMode == GoodwillMode.Window)) s.goodwillMode = GoodwillMode.Window;
                if (s.goodwillMode == GoodwillMode.Window)
                    s.goodwillWindowSeconds = Mathf.Max(5f, Mathf.Round(list.SliderLabeled("    " + "SB_GoodwillWindowSeconds".Translate(Mathf.RoundToInt(s.goodwillWindowSeconds)), s.goodwillWindowSeconds, 5f, 360f, 0.55f) / 5f) * 5f);   // Lune's Note (0.5.2): 上限 120 → 360 秒，5 秒一档
                if (list.RadioButton("SB_GoodwillOncePerDay".Translate(), s.goodwillMode == GoodwillMode.OncePerDay)) s.goodwillMode = GoodwillMode.OncePerDay;
                if (list.RadioButton("SB_GoodwillVanilla".Translate(), s.goodwillMode == GoodwillMode.Vanilla)) s.goodwillMode = GoodwillMode.Vanilla;
                Note(list, "SB_GoodwillTip");
                list.CheckboxLabeled("SB_Report".Translate(), ref s.friendlyFireReport, "SB_ReportTip".Translate());
            }

            if (prob)
            {
                Header(list, "SB_SpellHeader");
                SpellRow(list, ref s.spellSame, ref s.spellAlly, ref s.spellFriendly, ref s.spellNeutral);
                list.Label("SB_SpellAreaLabel".Translate());
                s.smallAreaRadius = Snap(list.SliderLabeled("    " + "SB_SmallAreaRadius".Translate(s.smallAreaRadius.ToString("0.#")), s.smallAreaRadius, 0.5f, 12f, 0.55f), 0.5f);
                s.smallAreaImmuneChance = Percent(list, "SB_SmallAreaImmuneChance", s.smallAreaImmuneChance, 0f, 1f, 0.05f);
                // Lune's Note (1.1): 智力门槛，来源自动识别（Isekai Leveling 的智力 / 原版智识技能），两种来源各存一个值
                int minI = SpellIntelligence.MinValue, maxI = SpellIntelligence.MaxValue;
                string src = (SpellIntelligence.UsesIsekai ? "SB_SpellIntSourceIsekai" : "SB_SpellIntSourceSkill").Translate();
                if (SpellIntelligence.UsesIsekai)
                    s.spellMinIntelligence = Mathf.RoundToInt(list.SliderLabeled("SB_SpellMinInt".Translate(Mathf.Clamp(s.spellMinIntelligence, minI, maxI), src), Mathf.Clamp(s.spellMinIntelligence, minI, maxI), minI, maxI, 0.55f));
                else
                    s.spellMinIntellectual = Mathf.RoundToInt(list.SliderLabeled("SB_SpellMinInt".Translate(Mathf.Clamp(s.spellMinIntellectual, minI, maxI), src), Mathf.Clamp(s.spellMinIntellectual, minI, maxI), minI, maxI, 0.55f));
                Note(list, "SB_SpellTip");
            }

            // Lune's Note (0.5.1): Hegemony 联动的赔偿设置，只在 Hegemony 启用时显示
            if (on && ModsConfig.IsActive("jaeger972.factionterritories2"))
            {
                Header(list, "SB_CompHeader");
                s.compBasePerPawn = Mathf.Round(list.SliderLabeled("SB_CompBase".Translate(Mathf.RoundToInt(s.compBasePerPawn)), s.compBasePerPawn, 0f, 1000f, 0.55f) / 10f) * 10f;
                s.compMarketPercent = Percent(list, "SB_CompMarket", s.compMarketPercent, 0f, 0.5f, 0.01f);
                s.compFactorHostile = Snap(list.SliderLabeled("SB_CompFactorHostile".Translate(s.compFactorHostile.ToString("0.00")), s.compFactorHostile, 0.5f, 3f, 0.55f), 0.05f);
                s.compFactorFriendly = Snap(list.SliderLabeled("SB_CompFactorFriendly".Translate(s.compFactorFriendly.ToString("0.00")), s.compFactorFriendly, 0.25f, 1.5f, 0.55f), 0.05f);
                s.compCapPerPawn = Mathf.Round(list.SliderLabeled("SB_CompCap".Translate(Mathf.RoundToInt(s.compCapPerPawn)), s.compCapPerPawn, 500f, 10000f, 0.55f) / 100f) * 100f;
                s.compDeathLimit = Mathf.RoundToInt(list.SliderLabeled("SB_CompDeathLimit".Translate(s.compDeathLimit), s.compDeathLimit, 1f, 20f, 0.55f));
                s.compDeadlineDays = Mathf.Round(list.SliderLabeled("SB_CompDeadline".Translate(Mathf.RoundToInt(s.compDeadlineDays)), s.compDeadlineDays, 3f, 60f, 0.55f));
                s.compRestorePercent = Percent(list, "SB_CompRestore", s.compRestorePercent, 0f, 1f, 0.05f);
                s.compFailGoodwillPerDeath = Mathf.RoundToInt(list.SliderLabeled("SB_CompFail".Translate(s.compFailGoodwillPerDeath), s.compFailGoodwillPerDeath, 5f, 50f, 0.55f));
                Note(list, "SB_CompTip");
            }

            Header(list, "SB_KnockoutHeader");
            list.CheckboxLabeled("SB_KnockoutCommand".Translate(), ref s.knockoutCommand);
            if (s.knockoutCommand) s.knockoutPainPerHit = Percent(list, "SB_KnockoutPainPerHit", s.knockoutPainPerHit, 0.05f, 1f, 0.05f);
            Note(list, "SB_KnockoutTip");

            Header(list, "SB_ControlHeader");
            s.controlKeep = Mathf.Clamp(Snap(list.SliderLabeled("SB_ControlKeep".Translate(s.controlKeep.ToStringPercent("0.#")), s.controlKeep, 0.001f, 0.2f, 0.55f), 0.001f), 0.001f, 0.2f);
            list.CheckboxLabeled("SB_ControlBlunt".Translate(), ref s.controlBlunt, "SB_ControlBluntTip".Translate());
            list.CheckboxLabeled("SB_ControlSkin".Translate(), ref s.controlSkin, "SB_ControlSkinTip".Translate());
            if (s.controlSkin) SkinPicker(list, s);
            IconPicker(list, s);
            Note(list, "SB_ControlTip");

            Header(list, "SB_VanillaHeader");
            list.CheckboxLabeled("SB_OverrideFriendlyFire".Translate(), ref s.overrideFriendlyFire, "SB_OverrideFriendlyFireTip".Translate());
            if (s.overrideFriendlyFire) s.friendlyFireChance = Percent(list, "SB_FriendlyFireChance", s.friendlyFireChance, 0f, 1f, 0.05f);

            Header(list, "SB_DebugHeader");
            list.CheckboxLabeled("SB_DebugLog".Translate(), ref s.debugLog, "SB_DebugLogTip".Translate());
            Note(list, "SB_DebugLogNote");

            list.Gap(14f);
            if (list.ButtonText("SB_ResetDefaults".Translate(), null, 0.45f)) ResetToDefaults(s);

            viewHeight = Mathf.Max(leftHeight, list.CurHeight) + 20f;
            list.End();
            Widgets.EndScrollView();
        }

        // ── 控件 ──

        private static void Header(Listing_Standard list, string key, bool first = false)
        {
            if (!first) list.Gap(10f);
            Text.Font = GameFont.Medium;
            list.Label(key.Translate());
            Text.Font = GameFont.Small;
            list.GapLine(6f);
        }

        private static void Note(Listing_Standard list, string key)
        {
            Text.Font = GameFont.Tiny;
            list.Label(("    " + key.Translate()).Colorize(NoteColor));
            Text.Font = GameFont.Small;
        }

        private static float Percent(Listing_Standard list, string key, float value, float min, float max, float step) =>
            Snap(list.SliderLabeled(key.Translate(value.ToStringPercent()), value, min, max, 0.55f), step);

        private static float Snap(float value, float step) => Mathf.Round(value / step) * step;

        /// <summary>分段按钮：左边标签，右边一排互斥选项，当前项高亮。</summary>
        private static T Segmented<T>(Listing_Standard list, string labelKey, T value, T[] options, string[] keys, string tipKey = null)
        {
            Rect row = list.GetRect(26f);
            Rect label = row.LeftPart(0.40f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(label, labelKey.Translate());
            if (tipKey != null) TooltipHandler.TipRegion(label, tipKey.Translate());
            Rect rest = row.RightPart(0.60f);
            float w = rest.width / options.Length;
            Text.Anchor = TextAnchor.MiddleCenter;
            for (int i = 0; i < options.Length; i++)
            {
                Rect b = new Rect(rest.x + i * w + 1f, rest.y + 1f, w - 2f, rest.height - 2f);
                bool selected = Equals(options[i], value);
                Widgets.DrawBoxSolid(b, selected ? SegOn : SegOff);
                Widgets.Label(b, keys[i].Translate());
                Widgets.DrawHighlightIfMouseover(b);
                if (Widgets.ButtonInvisible(b)) value = options[i];
            }
            Text.Anchor = TextAnchor.UpperLeft;
            list.Gap(2f);
            return value;
        }

        /// <summary>档位表的表头：其他派系 | 保护误伤。（0.5 起征召中/非征召两列合并成一列）</summary>
        private static void TierHeader(Listing_Standard list)
        {
            Rect row = list.GetRect(22f);
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(row.LeftPart(0.6f), "SB_TierColumn".Translate().Colorize(NoteColor));
            Text.Anchor = TextAnchor.MiddleCenter;
            Rect protect = new Rect(row.x + row.width * 0.6f, row.y, row.width * 0.4f, row.height);
            Widgets.Label(protect, "SB_TierProtect".Translate().Colorize(NoteColor));
            TooltipHandler.TipRegion(protect, "SB_TierProtectTip".Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
        }

        private static void TierRow(Listing_Standard list, string key, string tipKey, ref bool protect)
        {
            Rect row = list.GetRect(26f);
            Rect label = row.LeftPart(0.6f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(label, key.Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            TooltipHandler.TipRegion(label, tipKey.Translate());
            Widgets.DrawHighlightIfMouseover(row);
            Widgets.Checkbox(new Vector2(row.x + row.width * 0.8f - 12f, row.y + 1f), ref protect);
            list.Gap(2f);
        }

        /// <summary>法术：四个档位各一个勾，排一行。</summary>
        private static void SpellRow(Listing_Standard list, ref bool same, ref bool ally, ref bool friendly, ref bool neutral)
        {
            list.Label("SB_SpellTiers".Translate());
            Rect row = list.GetRect(26f);
            float w = row.width / 4f;
            SpellCell(new Rect(row.x, row.y, w, row.height), "SB_TierSame", ref same);
            SpellCell(new Rect(row.x + w, row.y, w, row.height), "SB_TierAlly", ref ally);
            SpellCell(new Rect(row.x + w * 2f, row.y, w, row.height), "SB_TierFriendly", ref friendly);
            SpellCell(new Rect(row.x + w * 3f, row.y, w, row.height), "SB_TierNeutral", ref neutral);
            list.Gap(2f);
        }

        private static void SpellCell(Rect cell, string key, ref bool value)
        {
            Widgets.Checkbox(new Vector2(cell.x + 4f, cell.y + 1f), ref value);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(cell.x + 32f, cell.y, cell.width - 32f, cell.height), key.Translate());
            Text.Anchor = TextAnchor.UpperLeft;
        }

        /// <summary>控伤按钮图标选择：左边标签，右边当前图标 + 名字，点开列出全部可选图标。</summary>
        private static void IconPicker(Listing_Standard list, SaferBuddiesSettings s)
        {
            Rect row = list.GetRect(32f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(row.LeftPart(0.40f), "SB_ControlIcon".Translate());
            Rect button = row.RightPart(0.60f);
            Widgets.DrawBoxSolid(button, SegOff);
            Widgets.DrawHighlightIfMouseover(button);
            GUI.DrawTexture(new Rect(button.x + 2f, button.y + 2f, 28f, 28f), ControlledDamage.IconFor(s.controlIcon));
            Widgets.Label(new Rect(button.x + 36f, button.y, button.width - 36f, button.height), ("SB_Icon_" + s.controlIcon).Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonInvisible(button))
            {
                var options = new System.Collections.Generic.List<FloatMenuOption>();
                foreach (string key in ControlledDamage.IconKeys)
                {
                    string k = key;
                    options.Add(new FloatMenuOption(("SB_Icon_" + k).Translate(), () => s.controlIcon = k, ControlledDamage.IconFor(k), Color.white));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            list.Gap(2f);
        }

        /// <summary>控伤时的武器外观选择（Lune's Note 1.1）：木棍 / 金华火腿 / 尖叫鸭。</summary>
        private static void SkinPicker(Listing_Standard list, SaferBuddiesSettings s)
        {
            Rect row = list.GetRect(28f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(row.LeftPart(0.40f), "    " + "SB_ControlSkinPick".Translate());
            Rect button = row.RightPart(0.60f);
            Widgets.DrawBoxSolid(button, SegOff);
            Widgets.DrawHighlightIfMouseover(button);
            Widgets.Label(new Rect(button.x + 8f, button.y, button.width - 8f, button.height), ControlSkin.LabelKey(s.controlSkinKey).Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonInvisible(button))
            {
                var options = new System.Collections.Generic.List<FloatMenuOption>();
                foreach (string key in ControlSkin.Keys)
                {
                    string k = key;
                    options.Add(new FloatMenuOption(ControlSkin.LabelKey(k).Translate(), () => s.controlSkinKey = k));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            list.Gap(2f);
        }

        /// <summary>恢复默认：把一份新设置的字段值抄回现有对象（Mod 存盘时用的是现有对象）。</summary>
        private static void ResetToDefaults(SaferBuddiesSettings target)
        {
            var fresh = new SaferBuddiesSettings();
            foreach (System.Reflection.FieldInfo f in typeof(SaferBuddiesSettings).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                f.SetValue(target, f.GetValue(fresh));
        }
    }
}
