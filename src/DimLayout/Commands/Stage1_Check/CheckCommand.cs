using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.CheckCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLCHECK 重疊偵測(唯讀); DLCLEAR 清除高亮。</summary>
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
                    Report(s, Lang.T("重疊", "重叠", "Overlaps"), found);
                    for (int i = 0; i < found.Count && i < MaxListed; i++) s.Print($"  {i + 1}. {s.Scene.Describe(found[i])}");
                    if (found.Count > MaxListed) s.Print(Lang.T($"  ... 其餘 {found.Count - MaxListed} 處可逐個瀏覽。", $"  ... 其余 {found.Count - MaxListed} 处可逐个浏览。", $"  ... {found.Count - MaxListed} more; step through them to view."));
                },
                s => Browse(s, found));
        }

        [CommandMethod("DLCLEAR", CommandFlags.Modal)]
        public void ClearMarks() => Highlighter.Clear();

        internal static void Report(Session s, string title, ICollection<Conflict> list)
        {
            int N(ConflictKind k) => list.Count(c => c.Kind == k);
            s.Print(Lang.T($"{title}: 共 {list.Count} 處 (文字-文字 {N(ConflictKind.TextText)}, 文字-標註線/界線 {N(ConflictKind.TextLine)}, ", $"{title}: 共 {list.Count} 处 (文字-文字 {N(ConflictKind.TextText)}, 文字-标注线/界线 {N(ConflictKind.TextLine)}, ", $"{title}: {list.Count} total (text-text {N(ConflictKind.TextText)}, text-dim/extension line {N(ConflictKind.TextLine)}, ")
                + Lang.T($"文字-圖形 {N(ConflictKind.TextGraphic)}, 標註線-標註線 {N(ConflictKind.LineLine)})", $"文字-图形 {N(ConflictKind.TextGraphic)}, 标注线-标注线 {N(ConflictKind.LineLine)})", $"text-geometry {N(ConflictKind.TextGraphic)}, dim line-dim line {N(ConflictKind.LineLine)})"));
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
                    var o = new PromptIntegerOptions(Lang.T($"\n按 Enter 看下一處, 或輸入序號 1-{list.Count}", $"\n回车看下一处, 或输入序号 1-{list.Count}", $"\nPress Enter for next, or type a number 1-{list.Count}"))
                    { AllowNone = true, LowerLimit = 1, UpperLimit = list.Count };
                    o.Keywords.Add("Previous", "P", Lang.T("上一處(P)", "上一处(P)", "Previous"));
                    o.Keywords.Add("Exit", "X", Lang.T("退出(X)", "退出(X)", "eXit"));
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
