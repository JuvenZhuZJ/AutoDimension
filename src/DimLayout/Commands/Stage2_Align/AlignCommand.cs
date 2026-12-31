using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.AlignCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLALIGN 把选中的平行标注对齐到基准标注或拾取点。</summary>
    public sealed class AlignCommand
    {
        [CommandMethod("DLALIGN", CommandHost.Flags)]
        public void Align()
        {
            ObjectId baseId = ObjectId.Null; V2 point = default;
            CommandHost.Run("DLALIGN", true,
                s =>
                {
                    var o = new PromptEntityOptions("\n选择基准标注") { AllowNone = false };
                    o.SetRejectMessage("\n请选择线性或对齐标注。");
                    o.AddAllowedClass(typeof(RotatedDimension), true);
                    o.AddAllowedClass(typeof(AlignedDimension), true);
                    o.Keywords.Add("Point", "P", "拾取点(P)");
                    PromptEntityResult r = s.Ed.GetEntity(o);
                    if (r.Status == PromptStatus.OK) { baseId = r.ObjectId; return true; }
                    if (r.Status != PromptStatus.Keyword) return false;
                    PromptPointResult p = s.Ed.GetPoint("\n拾取标注线要通过的点");
                    if (p.Status != PromptStatus.OK) return false;
                    point = GeometryReader.To2(p.Value.TransformBy(s.Ed.CurrentUserCoordinateSystem));
                    return true;
                },
                s =>
                {
                    List<DimModel> dims = s.Scene.Movable.ToList();
                    V2 dir;
                    if (!baseId.IsNull)
                    {
                        int i = s.Scene.Ids.IndexOf(baseId);
                        if (i < 0) { s.Print("无法读取基准标注。"); return; }
                        DimModel b = s.Scene.Scene.Dims[i];
                        dir = b.Dir; point = b.LinePt;
                    }
                    else
                    {
                        // 拾取点没有方向, 取选中标注中数量最多的方向
                        List<DimModel> lin = dims.Where(d => d.Kind == DimKind.Linear).ToList();
                        if (lin.Count == 0) { s.Print("没有可对齐的线性标注。"); return; }
                        dir = lin.GroupBy(d => lin.First(x => AlignPlanner.Parallel(x.Dir, d.Dir)))
                                 .OrderByDescending(g => g.Count()).First().Key.Dir;
                    }
                    List<LineShift> shifts = AlignPlanner.ToLine(dims, dir, point, out int skipped);
                    var ed = new DimEditor(s.Db, s.Scene);
                    int n = ed.ShiftLines(shifts, s.Scene.Engine, s.Tick);
                    s.Print($"已对齐 {n} 个标注; 已在位 {dims.Count - skipped - shifts.Count} 个; 方向不平行或非线性 {skipped} 个。");
                    s.PrintFailures(ed);
                });
        }
    }
}
