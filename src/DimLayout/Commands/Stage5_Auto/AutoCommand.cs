using System.Collections.Generic;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.AutoCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLAUTO 一鍵處理: 偵測、整理、對齊、避讓、再次偵測, 全部在同一個交易中。</summary>
    public sealed class AutoCommand
    {
        [CommandMethod("DLAUTO", CommandHost.Flags)]
        public void Auto()
        {
            AvoidResult r = null;
            CommandHost.Run("DLAUTO", true, null,
                s =>
                {
                    List<Conflict> before = s.Scene.Engine.DetectAll(s.Tick);
                    CheckCommand.Report(s, Lang.T("處理前重疊", "处理前重叠", "Overlaps before"), before);

                    bool switched = SmallStyle.Offer(s);
                    var ed = new DimEditor(s.Db, s.Scene);
                    if (switched) SmallStyle.Respace(s, s.Scene, ed);   // 已包含整理和對齊
                    else
                    {
                        ArrangeCommand.Execute(s, ed);
                        int n = ed.ShiftLines(AlignPlanner.SnapRows(s.Scene.Movable, s.Set), s.Scene.Engine, s.Tick);
                        s.Print(Lang.T($"對齊: 相近的排合併, 移動 {n} 個標註。", $"对齐: 相近的排合并, 移动 {n} 个标注。", $"Align: nearby rows merged, {n} dimension(s) moved."));
                    }
                    r = AvoidCommand.Execute(s, ed);

                    CheckCommand.Report(s, Lang.T("處理後重疊", "处理后重叠", "Overlaps after"), r.Remaining);
                    s.Print(Lang.T($"DLAUTO 完成: 重疊 {before.Count} 處 -> {r.After} 處。", $"DLAUTO 完成: 重叠 {before.Count} 处 -> {r.After} 处。", $"DLAUTO finished: overlaps {before.Count} -> {r.After}."));
                    s.PrintFailures(ed);
                },
                s => AvoidCommand.MarkRemaining(s, r.Remaining));
        }
    }
}
