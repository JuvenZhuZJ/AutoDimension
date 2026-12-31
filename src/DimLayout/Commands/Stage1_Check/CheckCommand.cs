using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.CheckCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLCHECK 重叠侦测(只读); DLCLEAR 清除高亮。</summary>
    public sealed class CheckCommand
    {
        private const int MaxListed = 30;

        [CommandMethod("DLCHECK", CommandHost.Flags)]
        public void Check()
        {
            List<Conflict> found = null;
            CommandHost.Run("DLCHECK", false, null,
                s =>
                {
                    found = s.Scene.Engine.DetectAll(s.Tick);
                    Report(s, "重叠", found);
                    for (int i = 0; i < found.Count && i < MaxListed; i++) s.Print($"  {i + 1}. {s.Scene.Describe(found[i])}");
                    if (found.Count > MaxListed) s.Print($"  ... 其余 {found.Count - MaxListed} 处可逐个浏览。");
                },
                s => Browse(s, found));
        }

        [CommandMethod("DLCLEAR", CommandFlags.Modal)]
        public void ClearMarks() => Highlighter.Clear();

        internal static void Report(Session s, string title, ICollection<Conflict> list)
        {
            int N(ConflictKind k) => list.Count(c => c.Kind == k);
            s.Print($"{title}: 共 {list.Count} 处 (文字-文字 {N(ConflictKind.TextText)}, 文字-标注线/界线 {N(ConflictKind.TextLine)}, "
                + $"文字-图形 {N(ConflictKind.TextGraphic)}, 标注线-标注线 {N(ConflictKind.LineLine)})");
        }

        private static void Browse(Session s, List<Conflict> list)
        {
            if (list == null || list.Count == 0) return;
            try
            {
                Highlighter.ShowConflicts(s.Scene, list);
                s.Ed.UpdateScreen();
                int i = -1;
                while (true)
                {
                    var o = new PromptIntegerOptions($"\n回车看下一处, 或输入序号 1-{list.Count}")
                    { AllowNone = true, LowerLimit = 1, UpperLimit = list.Count };
                    o.Keywords.Add("Previous", "P", "上一处(P)");
                    o.Keywords.Add("Exit", "X", "退出(X)");
                    PromptIntegerResult r = s.Ed.GetInteger(o);
                    if (r.Status == PromptStatus.None) i = (i + 1) % list.Count;
                    else if (r.Status == PromptStatus.OK) i = r.Value - 1;
                    else if (r.Status == PromptStatus.Keyword && r.StringResult == "Previous") i = i <= 0 ? list.Count - 1 : i - 1;
                    else return;    // 退出或 ESC
                    Box b = s.Scene.Engine.Regions(list[i]).Select(x => x.Box).Aggregate((x, y) => x.Union(y));
                    Highlighter.ZoomTo(s.Ed, b, 8 * s.Scene.Scene.Dims[list[i].A].TextHeight);
                    s.Print($"[{i + 1}/{list.Count}] {s.Scene.Describe(list[i])}");
                }
            }
            finally { Highlighter.Clear(); }
        }
    }
}
