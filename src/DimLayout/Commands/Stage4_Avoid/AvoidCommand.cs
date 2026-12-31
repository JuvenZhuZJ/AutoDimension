using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.AvoidCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLAVOID 自動避讓。</summary>
    public sealed class AvoidCommand
    {
        [CommandMethod("DLAVOID", CommandHost.Flags)]
        public void Avoid()
        {
            AvoidResult r = null;
            CommandHost.Run("DLAVOID", true, null,
                s =>
                {
                    int before = s.Scene.Engine.DetectAll(s.Tick).Count;
                    bool switched = SmallStyle.Offer(s);
                    var ed = new DimEditor(s.Db, s.Scene);
                    if (switched) SmallStyle.Respace(s, s.Scene, ed);
                    r = Execute(s, ed);
                    r.Before = before;
                    s.Print(Lang.T($"重疊: 處理前 {r.Before} 處, 處理後 {r.After} 處。", $"重叠: 处理前 {r.Before} 处, 处理后 {r.After} 处。", $"Overlaps: {r.Before} before, {r.After} after."));
                    s.PrintFailures(ed);
                },
                s => MarkRemaining(s, r.Remaining));
        }

        internal static AvoidResult Execute(Session s, DimEditor ed)
        {
            PrintLimits(s);
            AvoidResult r = AvoidSolver.RunAll(s.Scene.Engine, s.Set, ed, s.Tick);
            if (r.Rows > 0) s.Print(Lang.T($"排開: {r.Rows} 個標註整體外移或把文字放回標註線旁。", $"排开: {r.Rows} 个标注整体外移或把文字放回标注线旁。", $"Rows: {r.Rows} dimension(s) moved out as a whole or had their text put back beside the line."));
            int N(Strategy k) => r.Used.TryGetValue(k, out int v) ? v : 0;
            s.Print(Lang.T($"避讓: 移動 {r.Moved.Count} 個標註, 迭代 {r.Iterations} 輪 (沿線移動 {N(Strategy.SlideText)}, 換側 {N(Strategy.FlipSide)}, 轉動 {N(Strategy.Turn)}, ", $"避让: 移动 {r.Moved.Count} 个标注, 迭代 {r.Iterations} 轮 (沿线移动 {N(Strategy.SlideText)}, 换侧 {N(Strategy.FlipSide)}, 转动 {N(Strategy.Turn)}, ", $"Avoid: {r.Moved.Count} dimension(s) moved in {r.Iterations} iteration(s) (slid along line {N(Strategy.SlideText)}, flipped side {N(Strategy.FlipSide)}, turned {N(Strategy.Turn)}, ")
                + Lang.T($"標註線外移 {N(Strategy.OffsetLine)}, 加引線 {N(Strategy.Leader)}; 試放後放棄 {r.Rejected} 次)", $"标注线外移 {N(Strategy.OffsetLine)}, 加引线 {N(Strategy.Leader)}; 试放后放弃 {r.Rejected} 次)", $"line moved out {N(Strategy.OffsetLine)}, leader added {N(Strategy.Leader)}; {r.Rejected} trial(s) rejected)"));
            return r;
        }

        /// <summary>列出實際使用的距離(圖形單位)。設定與字高不相稱時, 避讓幾乎不可能成功, 因此明確提醒。</summary>
        private static void PrintLimits(Session s)
        {
            List<DimModel> dims = s.Scene.Movable.Where(d => d.HasText).OrderBy(d => d.TextHeight).ToList();
            if (dims.Count == 0) return;
            DimModel m = dims[dims.Count / 2];
            string F(double mm) => (mm * m.Scale).ToString("0.###");
            s.Print(Lang.T($"使用的距離(圖形單位): 字高 {m.TextHeight:0.###}, 文字間隙 {F(s.Set.TextGap)}, 首排 {F(s.Set.FirstRow)}, 排距 {F(s.Set.RowSpacing)}, 最大移動 {F(s.Set.MaxMove)}。",
                $"使用的距离(图形单位): 字高 {m.TextHeight:0.###}, 文字间隙 {F(s.Set.TextGap)}, 首排 {F(s.Set.FirstRow)}, 排距 {F(s.Set.RowSpacing)}, 最大移动 {F(s.Set.MaxMove)}。",
                $"Distances used (drawing units): text height {m.TextHeight:0.###}, clearance {F(s.Set.TextGap)}, first row {F(s.Set.FirstRow)}, row spacing {F(s.Set.RowSpacing)}, max move {F(s.Set.MaxMove)}."));
            if (s.Set.MaxMove * m.Scale < 4 * m.TextHeight)
                s.Print(Lang.T("  注意: 最大移動距離不到字高的 4 倍, 很可能避不開。請在 DLSET 中加大最大移動距離, 或把強制比例設為 0。",
                    "  注意: 最大移动距离不到字高的 4 倍, 很可能避不开。请在 DLSET 中加大最大移动距离, 或把强制比例设为 0。",
                    "  Note: the maximum move is less than 4 times the text height, so overlaps may not clear. In DLSET, increase the maximum move or set the forced scale to 0."));
        }

        /// <summary>未解決的用黃色臨時框標記, 保留到下一個 DL 命令、DLCLEAR 或切換圖面。</summary>
        internal static void MarkRemaining(Session s, List<Conflict> rest)
        {
            if (rest.Count == 0) return;
            Highlighter.ShowConflicts(s.Scene, rest, 2);
            s.Ed.UpdateScreen();
            foreach (Conflict c in rest.Take(20)) s.Print(Lang.T("  未解決: ", "  未解决: ", "  Unresolved: ") + s.Scene.Describe(c));
            s.Print(Lang.T($"未解決的 {rest.Count} 處已用黃色框臨時標記(不寫入圖面), 輸入 DLCLEAR 清除, 用 DLCHECK 逐個檢視。", $"未解决的 {rest.Count} 处已用黄色框临时标记(不写入图纸), 输入 DLCLEAR 清除, 用 DLCHECK 逐个查看。", $"{rest.Count} unresolved overlap(s) marked with temporary yellow boxes (not saved in the drawing). DLCLEAR removes them; DLCHECK steps through them."));
        }
    }
}
