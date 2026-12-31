using System.Collections.Generic;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.AutoCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLAUTO 一键处理: 侦测、整理、对齐、避让、再次侦测, 全部在同一个事务中。</summary>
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
                    CheckCommand.Report(s, "处理前重叠", before);

                    var ed = new DimEditor(s.Db, s.Scene);
                    ArrangeCommand.Execute(s, ed);
                    int n = ed.ShiftLines(AlignPlanner.SnapRows(s.Scene.Movable, s.Set), s.Scene.Engine, s.Tick);
                    s.Print($"对齐: 相近的排合并, 移动 {n} 个标注。");
                    r = AvoidCommand.Execute(s, ed);

                    CheckCommand.Report(s, "处理后重叠", r.Remaining);
                    s.Print($"DLAUTO 完成: 重叠 {before.Count} 处 -> {r.After} 处。");
                    s.PrintFailures(ed);
                },
                s => AvoidCommand.MarkRemaining(s, r.Remaining));
        }
    }
}
