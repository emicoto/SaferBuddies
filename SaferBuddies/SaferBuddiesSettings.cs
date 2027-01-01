// Lune's Note: 全部可调设置（0.4 重构版）。
// 三种模式：真免伤 / 概率免伤与减伤（默认）/ 全关。
// 态度：同派系一个开关；其他派系按「同盟 / 友好（好感≥25）/ 中立（-10~25）」× 攻击者「征召中（交战）/ 非征召」。
// 情景：斗殴、制服（殖民者打囚犯奴隶暴走者）、反抗（暴走者囚犯奴隶打殖民者）。
// 伤害类型：普通（枪、近战、炮塔子弹）走清醒可控；爆炸扩散按档位；Mana 法术按档位 + 确定半径的小范围几率。
using Verse;

namespace SaferBuddies
{
    public enum ProtectionMode { TrueImmunity, Probabilistic, Off }
    public enum LowCapacityMode { Ignore, Shaky, SkipChecks }
    public enum GoodwillMode { Vanilla, Window, OncePerDay }
    /// <summary>斗殴：减伤或免伤。</summary>
    public enum BrawlMode { Reduce, Immune }
    /// <summary>反抗（暴走者 / 囚犯 / 奴隶打正常殖民者）：不保护、减伤或免伤。</summary>
    public enum RebelMode { Off, Reduce, Immune }
    /// <summary>爆炸扩散的处理方式。</summary>
    public enum BlastMode { None, Reduce, Immune }

    /// <summary>受害者属于哪一档。</summary>
    public enum Tier { Same, Ally, Friendly, Neutral, Unprotected }

    public class SaferBuddiesSettings : ModSettings
    {
        public ProtectionMode mode = ProtectionMode.Probabilistic;

        // ── 保护谁 ──
        public bool protectSameFaction = true;
        public bool includeAnimalsAndMechs = true;
        // Lune's Note (0.5): 征召中/非征召两列合并成每档一个「保护误伤」开关，故意与否改由意图判定决定。
        public bool protectOwnBuildings = true;   // 防拆家：自家建筑也防误伤
        public bool protectSlaves = true;         // Lune's Note (1.1): 奴隶单独一个开关（同派系保护开着时才看）
        public bool allyProtect = true, friendlyProtect = true, neutralProtect = true;

        // ── 情景 ──
        public BrawlMode brawl = BrawlMode.Reduce;
        public float subdueKeep = 0.5f;
        public RebelMode rebel = RebelMode.Off;

        // ── 清醒可控与手抖（概率模式）──
        public float steadyChanceSame = 1f;
        public float steadyChanceOther = 0.75f;
        public float reducePercent = 0.1f;
        public bool shakyTraits = true;
        public LowCapacityMode lowCapacityMode = LowCapacityMode.Shaky;
        public float shakyMinConsciousness = 0.6f;
        public float shakyMinManipulation = 0.5f;

        // ── 爆炸扩散（概率模式）──
        public BlastMode blastSame = BlastMode.Reduce, blastAlly = BlastMode.Reduce, blastFriendly = BlastMode.None, blastNeutral = BlastMode.None;
        public bool trapsNoSpring = true;

        // ── Mana Odyssey 法术（概率模式）──
        public bool spellSame = true, spellAlly = true, spellFriendly = false, spellNeutral = false;
        public float smallAreaRadius = 4f;
        public float smallAreaImmuneChance = 0.75f;
        // Lune's Note (1.1): 法术免伤要求施法者最低智力。装了 Isekai Leveling 看它的 INT（1～它的上限），否则看智识技能（0～技能上限）。两种来源各存一个门槛。
        public int spellMinIntelligence = 20;
        public int spellMinIntellectual = 6;

        // ── 好感（概率模式）──
        public GoodwillMode goodwillMode = GoodwillMode.Window;
        public float goodwillWindowSeconds = 20f;
        public bool friendlyFireReport = true;      // 战斗结束后发误伤报告（0.5.2）

        // Lune's Note (0.5.1): Hegemony 联动——误伤致死的赔偿协商（联动 DLL 读这些值；设置页只在 Hegemony 启用时显示）
        public float compBasePerPawn = 100f;        // 每个人的保底赔偿（白银）
        public float compMarketPercent = 0.10f;     // 另加死者市场价值的比例（有些 mod 会把市场价值叠到天价，所以可调）
        public float compFactorHostile = 1.5f;      // 战斗前好感 ≤ 0 时的倍率
        public float compFactorFriendly = 0.75f;    // 战斗前好感 100 时的倍率（好感 50 固定 1 倍，中间按直线）
        public float compCapPerPawn = 3000f;        // 每个人的赔偿上限
        public int compDeathLimit = 5;              // 一场战斗误伤致死超过这么多人，不协商，直接扣好感
        public float compDeadlineDays = 15f;        // 付款期限
        public float compRestorePercent = 0.5f;     // 付清后恢复这场战斗因误伤被扣掉的好感的比例
        public int compFailGoodwillPerDeath = 15;   // 不付或协商破裂：每死一个人扣多少好感（另外 Hegemony 会照常记仇）

        // ── 击倒指令 ──
        public bool knockoutCommand = true;
        public float knockoutPainPerHit = 0.3f;

        // Lune's Note: 控伤模式（殖民者按钮）。保留比例 0.1%～20%，最少 1 点；利器（刀、枪）可转为钝伤，法术不转。
        public float controlKeep = 0.05f;
        public bool controlBlunt = true;
        // Lune's Note (1.1): 控伤时手上武器只换显示外观（木棍 / 金华火腿 / 尖叫鸭），武器本身不动
        public bool controlSkin = true;
        public string controlSkinKey = "Club";
        /// <summary>控伤按钮图标：Ham / Sword / Duck / Potato / SweetPotato（对应 UI/Commands/SB_ControlIcon_*）。</summary>
        public string controlIcon = "Ham";

        // ── 原版流弹误伤几率（覆盖难度设置）──
        public bool overrideFriendlyFire = false;
        public float friendlyFireChance = 0.4f;

        // ── 调试 ──
        public bool debugLog = false;

        public bool TrueImmunity => mode == ProtectionMode.TrueImmunity;
        public bool Off => mode == ProtectionMode.Off;

        public bool TierProtected(Tier tier)
        {
            switch (tier)
            {
                case Tier.Same: return protectSameFaction;
                case Tier.Ally: return allyProtect;
                case Tier.Friendly: return friendlyProtect;
                case Tier.Neutral: return neutralProtect;
                default: return false;
            }
        }

        public BlastMode BlastFor(Tier tier)
        {
            switch (tier)
            {
                case Tier.Same: return blastSame;
                case Tier.Ally: return blastAlly;
                case Tier.Friendly: return blastFriendly;
                case Tier.Neutral: return blastNeutral;
                default: return BlastMode.None;
            }
        }

        public bool SpellFor(Tier tier)
        {
            switch (tier)
            {
                case Tier.Same: return spellSame;
                case Tier.Ally: return spellAlly;
                case Tier.Friendly: return spellFriendly;
                case Tier.Neutral: return spellNeutral;
                default: return false;
            }
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref mode, "mode", ProtectionMode.Probabilistic);
            Scribe_Values.Look(ref protectSameFaction, "protectSameFaction", true);
            Scribe_Values.Look(ref includeAnimalsAndMechs, "includeAnimalsAndMechs", true);
            Scribe_Values.Look(ref protectOwnBuildings, "protectOwnBuildings", true);
            Scribe_Values.Look(ref protectSlaves, "protectSlaves", true);
            Scribe_Values.Look(ref allyProtect, "allyProtect", true);
            Scribe_Values.Look(ref friendlyProtect, "friendlyProtect", true);
            Scribe_Values.Look(ref neutralProtect, "neutralProtect", true);
            Scribe_Values.Look(ref brawl, "brawl", BrawlMode.Reduce);
            Scribe_Values.Look(ref subdueKeep, "subdueKeep", 0.5f);
            Scribe_Values.Look(ref rebel, "rebel", RebelMode.Off);
            Scribe_Values.Look(ref steadyChanceSame, "steadyChanceSame", 1f);
            Scribe_Values.Look(ref steadyChanceOther, "steadyChanceOther", 0.75f);
            Scribe_Values.Look(ref reducePercent, "reducePercent", 0.1f);
            Scribe_Values.Look(ref shakyTraits, "shakyTraits", true);
            Scribe_Values.Look(ref lowCapacityMode, "lowCapacityMode", LowCapacityMode.Shaky);
            Scribe_Values.Look(ref shakyMinConsciousness, "shakyMinConsciousness", 0.6f);
            Scribe_Values.Look(ref shakyMinManipulation, "shakyMinManipulation", 0.5f);
            Scribe_Values.Look(ref blastSame, "blastSame", BlastMode.Reduce);
            Scribe_Values.Look(ref blastAlly, "blastAlly", BlastMode.Reduce);
            Scribe_Values.Look(ref blastFriendly, "blastFriendly", BlastMode.None);
            Scribe_Values.Look(ref blastNeutral, "blastNeutral", BlastMode.None);
            Scribe_Values.Look(ref trapsNoSpring, "trapsNoSpring", true);
            Scribe_Values.Look(ref spellSame, "spellSame", true);
            Scribe_Values.Look(ref spellAlly, "spellAlly", true);
            Scribe_Values.Look(ref spellFriendly, "spellFriendly", false);
            Scribe_Values.Look(ref spellNeutral, "spellNeutral", false);
            Scribe_Values.Look(ref smallAreaRadius, "smallAreaRadius", 4f);
            Scribe_Values.Look(ref smallAreaImmuneChance, "smallAreaImmuneChance", 0.75f);
            Scribe_Values.Look(ref spellMinIntelligence, "spellMinIntelligence", 20);
            Scribe_Values.Look(ref spellMinIntellectual, "spellMinIntellectual", 6);
            Scribe_Values.Look(ref goodwillMode, "goodwillMode", GoodwillMode.Window);
            Scribe_Values.Look(ref goodwillWindowSeconds, "goodwillWindowSeconds", 20f);
            Scribe_Values.Look(ref friendlyFireReport, "friendlyFireReport", true);
            Scribe_Values.Look(ref compBasePerPawn, "compBasePerPawn", 100f);
            Scribe_Values.Look(ref compMarketPercent, "compMarketPercent", 0.10f);
            Scribe_Values.Look(ref compFactorHostile, "compFactorHostile", 1.5f);
            Scribe_Values.Look(ref compFactorFriendly, "compFactorFriendly", 0.75f);
            Scribe_Values.Look(ref compCapPerPawn, "compCapPerPawn", 3000f);
            Scribe_Values.Look(ref compDeathLimit, "compDeathLimit", 5);
            Scribe_Values.Look(ref compDeadlineDays, "compDeadlineDays", 15f);
            Scribe_Values.Look(ref compRestorePercent, "compRestorePercent", 0.5f);
            Scribe_Values.Look(ref compFailGoodwillPerDeath, "compFailGoodwillPerDeath", 15);
            Scribe_Values.Look(ref knockoutCommand, "knockoutCommand", true);
            Scribe_Values.Look(ref knockoutPainPerHit, "knockoutPainPerHit", 0.3f);
            Scribe_Values.Look(ref controlKeep, "controlKeep", 0.05f);
            Scribe_Values.Look(ref controlBlunt, "controlBlunt", true);
            Scribe_Values.Look(ref controlSkin, "controlSkin", true);
            Scribe_Values.Look(ref controlSkinKey, "controlSkinKey", "Club");
            Scribe_Values.Look(ref controlIcon, "controlIcon", "Ham");
            Scribe_Values.Look(ref overrideFriendlyFire, "overrideFriendlyFire", false);
            Scribe_Values.Look(ref friendlyFireChance, "friendlyFireChance", 0.4f);
            Scribe_Values.Look(ref debugLog, "debugLog", false);
        }
    }
}
