using System.Linq;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.ArrangeCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLARRANGE 標註整理: 小尺寸靠內, 總尺寸靠外, 統一排距。</summary>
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
            int n = ArrangePlanner.Execute(r, s.Scene.Engine, ed, s.Tick);
            int other = s.Scene.Movable.Count(d => d.Kind != DimKind.Linear);
            s.Print(Lang.T($"整理: {r.Clusters} 組, 移動 {n} 個標註", $"整理: {r.Clusters} 组, 移动 {n} 个标注", $"Arrange: {r.Clusters} group(s), {n} dimension(s) moved") + (other > 0 ? Lang.T($"; 角度/半徑/直徑/座標標註 {other} 個不參與分排", $"; 角度/半径/直径/坐标标注 {other} 个不参与分排", $"; {other} angular/radial/diametric/ordinate dimension(s) not arranged in rows") : "") + "。");
            if (r.Widened > 0) s.Print(Lang.T($"  其中 {r.Widened} 組因文字較高, 排間距已自動加大。", $"  其中 {r.Widened} 组因文字较高, 排间距已自动加大。", $"  Row spacing was increased for {r.Widened} group(s) because of tall text."));
        }
    }
}
