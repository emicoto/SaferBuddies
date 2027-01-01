// Lune's Note: 控伤模式。殖民者（自由殖民者，不含奴隶、动物、机械体）按钮栏里一个开关；
// 开着时这个小人造成的所有伤害 × 设置里的保留比例（0.1%～20%），最少 1 点（原伤害本来不到 1 的不加）。
// 刀和枪这类利器伤害可转为钝伤（不流血、不断肢）；Mana 法术只压伤害量，不转钝伤。
// 和防误伤叠加：先按控伤压，再走防误伤判定。与保护模式无关，「关闭所有保护」时也照样生效。
// 谁开着存在存档里（GameComponent），读档后保留。按钮图标可在设置里换（金华火腿 / 缠布剑 / 尖叫鸭 / 土豆 / 红薯）。
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaferBuddies
{
    public class GameComponent_ControlledDamage : GameComponent
    {
        private HashSet<Pawn> pawns = new HashSet<Pawn>();

        public static GameComponent_ControlledDamage Instance => Current.Game?.GetComponent<GameComponent_ControlledDamage>();

        public GameComponent_ControlledDamage(Game game) { }

        public bool IsOn(Pawn p) => pawns.Contains(p);

        public void Toggle(Pawn p)
        {
            if (!pawns.Remove(p)) pawns.Add(p);
        }

        public override void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving) pawns.RemoveWhere(p => p == null || p.Destroyed);
            Scribe_Collections.Look(ref pawns, "pawns", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (pawns == null) pawns = new HashSet<Pawn>();
                pawns.RemoveWhere(p => p == null);
            }
        }
    }

    public static class ControlledDamage
    {
        /// <summary>可选的按钮图标（设置里选），键对应贴图 UI/Commands/ControlIcons/键 和翻译 SB_Icon_键。</summary>
        public static readonly string[] IconKeys = { "Ham", "Sword", "Duck", "Potato", "SweetPotato" };
        private static readonly Dictionary<string, Texture2D> icons = new Dictionary<string, Texture2D>();

        public static Texture2D IconFor(string key)
        {
            if (string.IsNullOrEmpty(key)) key = IconKeys[0];
            if (!icons.TryGetValue(key, out Texture2D tex))
            {
                tex = ContentFinder<Texture2D>.Get("UI/Commands/ControlIcons/" + key, false)
                      ?? ContentFinder<Texture2D>.Get("UI/Commands/ControlIcons/" + IconKeys[0], false) ?? BaseContent.BadTex;
                icons[key] = tex;
            }
            return tex;
        }

        public static Texture2D Icon => IconFor(SaferBuddiesMod.Settings.controlIcon);

        /// <summary>这个小人开着控伤吗（只认自由殖民者，变成奴隶、换派系后自动失效）。</summary>
        public static bool IsOn(Pawn p) => p != null && p.IsFreeColonist && (GameComponent_ControlledDamage.Instance?.IsOn(p) ?? false);

        /// <summary>按控伤改写这一下。返回 true 表示改过（调试日志用）。</summary>
        public static bool Apply(Pawn attacker, Thing victim, ref DamageInfo dinfo, out string note)
        {
            note = null;
            if (!IsOn(attacker) || dinfo.Def == null) return false;
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            float before = dinfo.Amount;
            string converted = "";
            if (s.controlBlunt && dinfo.Def.armorCategory == DamageArmorCategoryDefOf.Sharp && SpellAreaProbe.RadiusOf(victim, dinfo) < 0f)
            {
                converted = $" {dinfo.Def.defName}→Blunt";
                dinfo.Def = DamageDefOf.Blunt;
            }
            dinfo.SetAmount(FriendlyFireRules.ReducedAmount(before, s.controlKeep));
            note = $"控伤 {before:0.#} → {dinfo.Amount:0.#}{converted}";
            return true;
        }
    }

    /// <summary>按钮：只给玩家的自由殖民者。</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_PawnGetGizmos_ControlledDamage
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> gizmos, Pawn __instance)
        {
            foreach (Gizmo g in gizmos) yield return g;
            if (!__instance.IsFreeColonist || __instance.Dead) yield break;
            GameComponent_ControlledDamage comp = GameComponent_ControlledDamage.Instance;
            if (comp == null) yield break;
            Pawn pawn = __instance;
            yield return new Command_Toggle
            {
                defaultLabel = "SB_ControlledDamageLabel".Translate(),
                defaultDesc = "SB_ControlledDamageDesc".Translate(SaferBuddiesMod.Settings.controlKeep.ToStringPercent("0.#")),
                icon = ControlledDamage.Icon,
                isActive = () => comp.IsOn(pawn),
                toggleAction = () => comp.Toggle(pawn),
            };
        }
    }

    // Lune's Note (1.1): 控伤时手上武器的显示外观（Lune 的设计：可选，默认木棍，也可选金华火腿、尖叫鸭）。
    // 只换画出来的贴图，武器本身、伤害、掉落都不动。挂在 PawnRenderUtility.DrawEquipmentAiming 上：
    // 每帧每个拿武器的小人都会经过，所以先做最便宜的判断（开关 → 持有者 → HashSet 查询），不满足就原样放行。
    public static class ControlSkin
    {
        public static readonly string[] Keys = { "Club", "Ham", "Duck" };
        private static readonly Dictionary<string, (Graphic graphic, float angle)> cache = new Dictionary<string, (Graphic, float)>();

        /// <summary>按键取外观；取不到（贴图缺失等）返回 null。</summary>
        public static (Graphic graphic, float angle)? For(string key)
        {
            if (string.IsNullOrEmpty(key)) key = Keys[0];
            if (cache.TryGetValue(key, out var hit)) return hit.graphic == null ? ((Graphic, float)?)null : hit;
            (Graphic, float) made = (null, 0f);
            try
            {
                switch (key)
                {
                    case "Ham": made = FromDef(SBDefOf.SB_JinhuaHamSealed, Color.white); break;
                    case "Duck": made = FromDef(SBDefOf.SB_ScreamingDuck, Color.white); break;
                    default:
                        ThingDef club = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_Club");
                        made = FromDef(club, ThingDefOf.WoodLog?.stuffProps?.color ?? new Color(0.6f, 0.45f, 0.3f));
                        break;
                }
            }
            catch (System.Exception e) { Log.ErrorOnce("[Safer Buddies] controlled damage skin failed: " + e, 0x53424211); }
            cache[key] = made;
            return made.Item1 == null ? ((Graphic, float)?)null : made;
        }

        private static (Graphic, float) FromDef(ThingDef def, Color color)
        {
            if (def?.graphicData == null) return (null, 0f);
            Graphic g = GraphicDatabase.Get<Graphic_Single>(def.graphicData.texPath, ShaderDatabase.Cutout, def.graphicData.drawSize, color);
            return (g, def.equippedAngleOffset);
        }

        public static string LabelKey(string key) => "SB_Skin_" + (string.IsNullOrEmpty(key) ? Keys[0] : key);
    }

    [HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawEquipmentAiming))]
    public static class Patch_DrawEquipmentAiming_ControlSkin
    {
        public static bool Prefix(Thing eq, Vector3 drawLoc, float aimAngle)
        {
            SaferBuddiesSettings s = SaferBuddiesMod.Settings;
            if (!s.controlSkin || !(eq?.ParentHolder is Pawn_EquipmentTracker tracker) || !ControlledDamage.IsOn(tracker.pawn)) return true;
            var skin = ControlSkin.For(s.controlSkinKey);
            if (skin == null) return true;
            Graphic graphic = skin.Value.graphic;
            float offset = skin.Value.angle;

            // 下面照抄原版 DrawEquipmentAiming 的朝向与后坐力，只把贴图和握持角度换成外观的
            float num = aimAngle - 90f;
            Mesh mesh;
            if (aimAngle > 20f && aimAngle < 160f) { mesh = MeshPool.plane10; num += offset; }
            else if (aimAngle > 200f && aimAngle < 340f) { mesh = MeshPool.plane10Flip; num -= 180f; num -= offset; }
            else { mesh = MeshPool.plane10; num += offset; }
            num %= 360f;
            CompEquippable equippable = eq.TryGetComp<CompEquippable>();
            if (equippable != null)
            {
                EquipmentUtility.Recoil(eq.def, EquipmentUtility.GetRecoilVerb(equippable.AllVerbs), out Vector3 drawOffset, out float angleOffset, aimAngle);
                drawLoc += drawOffset;
                num += angleOffset;
            }
            Matrix4x4 matrix = Matrix4x4.TRS(drawLoc, Quaternion.AngleAxis(num, Vector3.up), new Vector3(graphic.drawSize.x, 0f, graphic.drawSize.y));
            Graphics.DrawMesh(mesh, matrix, graphic.MatSingle, 0);
            return false;
        }
    }
}
