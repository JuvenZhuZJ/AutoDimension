using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.AvoidCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLAVOID 自动避让。</summary>
    public sealed class AvoidCommand
    {
        [CommandMethod("DLAVOID", CommandHost.Flags)]
        public void Avoid()
        {
            AvoidResult r = null;
            CommandHost.Run("DLAVOID", true, null,
                s =>
                {
                    var ed = new DimEditor(s.Db, s.Scene);
                    r = Execute(s, ed);
                    s.Print($"重叠: 处理前 {r.Before} 处, 处理后 {r.After} 处。");
                    s.PrintFailures(ed);
                },
                s => MarkRemaining(s, r.Remaining));
        }

        internal static AvoidResult Execute(Session s, DimEditor ed)
        {
            AvoidResult r = new AvoidSolver(s.Scene.Engine, s.Set, ed, s.Tick).Run();
            int N(Strategy k) => r.Used.TryGetValue(k, out int v) ? v : 0;
            s.Print($"避让: 移动 {r.Moved.Count} 个标注, 迭代 {r.Iterations} 轮 (沿线移动 {N(Strategy.SlideText)}, 换侧 {N(Strategy.FlipSide)}, "
                + $"标注线外移 {N(Strategy.OffsetLine)}, 加引线 {N(Strategy.Leader)}; 试放后放弃 {r.Rejected} 次)");
            return r;
        }

        /// <summary>未解决的用黄色临时框标记, 保留到下一个 DL 命令、DLCLEAR 或切换图纸。</summary>
        internal static void MarkRemaining(Session s, List<Conflict> rest)
        {
            if (rest.Count == 0) return;
            Highlighter.ShowConflicts(s.Scene, rest, 2);
            s.Ed.UpdateScreen();
            foreach (Conflict c in rest.Take(20)) s.Print("  未解决: " + s.Scene.Describe(c));
            s.Print($"未解决的 {rest.Count} 处已用黄色框临时标记(不写入图纸), 输入 DLCLEAR 清除, 用 DLCHECK 逐个查看。");
        }
    }
}
