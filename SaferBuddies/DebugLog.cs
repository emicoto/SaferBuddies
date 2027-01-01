// Lune's Note: 调试日志（设置里打开才写）。每一次「玩家这边打到非敌对的人或建筑」都记一行完整判定过程，
// 外加所有对玩家不利的好感变动、关系转为敌对的那一刻。关着时不拼任何字符串，零开销。
using System.Text;
using RimWorld;
using Verse;

namespace SaferBuddies
{
    public static class DebugLog
    {
        public static bool On => SaferBuddiesMod.Settings != null && SaferBuddiesMod.Settings.debugLog;

        public static void Write(string line) => Log.Message("[Safer Buddies] " + line);

        /// <summary>「名字(派系)」，建筑带 defName。</summary>
        public static string Who(Thing t)
        {
            if (t == null) return "无";
            string faction = t.Faction?.Name ?? "无派系";
            return t is Pawn p ? $"{p.LabelShort}({faction})" : $"{t.LabelShort}[{t.def?.defName}]({faction})";
        }

        /// <summary>出手小人当下的任务：用来看「故意 / 误伤」是怎么认的。</summary>
        public static string JobOf(Pawn p)
        {
            Verse.AI.Job job = p?.CurJob;
            if (job == null) return "任务=无";
            return $"任务={job.def?.defName}{(job.playerForced ? "(玩家下令)" : "")} 目标={job.targetA}";
        }

        /// <summary>调用栈里最近几层「别人的」方法（跳过本 mod 和 Harmony 自己的），找扣好感、翻脸是谁触发的。</summary>
        public static string Callers(int max)
        {
            var stack = new System.Diagnostics.StackTrace(2, false);
            var frames = new System.Collections.Generic.List<string>();
            for (int i = 0; i < stack.FrameCount && frames.Count < max; i++)
            {
                System.Reflection.MethodBase m = stack.GetFrame(i)?.GetMethod();
                if (m == null) continue;
                string ns = m.DeclaringType?.Namespace ?? "";
                if (ns.StartsWith("SaferBuddies") || ns.StartsWith("HarmonyLib")) continue;
                // Harmony 换过的方法显示成 DMD<Type::Method>，原样保留就看得懂
                frames.Add(m.DeclaringType != null ? m.DeclaringType.Name + "." + m.Name : m.Name);
            }
            return string.Join(" ← ", frames);
        }

        public static void Note(StringBuilder trace, string text)
        {
            if (trace != null) trace.Append(" | ").Append(text);
        }
    }
}
