using System.Linq;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.ArrangeCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLARRANGE 标注整理: 小尺寸靠内, 总尺寸靠外, 统一排距。</summary>
    public sealed class ArrangeCommand
    {
        [CommandMethod("DLARRANGE", CommandHost.Flags)]
        public void Arrange()
        {
            CommandHost.Run("DLARRANGE", true, null, s =>
            {
                var ed = new DimEditor(s.Db, s.Scene);
                Execute(s, ed);
                s.PrintFailures(ed);
            });
        }

        internal static void Execute(Session s, DimEditor ed)
        {
            ArrangeResult r = ArrangePlanner.Plan(s.Scene.Movable, s.Scene.Engine, s.Set, s.Tick);
            int n = ed.ShiftLines(r.Shifts, s.Scene.Engine, s.Tick);
            int other = s.Scene.Movable.Count(d => d.Kind != DimKind.Linear);
            s.Print($"整理: {r.Clusters} 组, 移动 {n} 个标注" + (other > 0 ? $"; 角度/半径/直径/坐标标注 {other} 个不参与分排" : "") + "。");
            if (r.Widened > 0) s.Print($"  其中 {r.Widened} 组因文字较高, 排间距已自动加大。");
        }
    }
}
