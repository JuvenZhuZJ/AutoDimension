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
    /// <summary>DLALIGN 把選中的平行標註對齊到基準標註或拾取點。</summary>
    public sealed class AlignCommand
    {
        [CommandMethod("DLALIGN", CommandHost.Flags)]
        public void Align()
        {
            ObjectId baseId = ObjectId.Null; V2 point = default;
            CommandHost.Run("DLALIGN", true,
                s =>
                {
                    var o = new PromptEntityOptions(Lang.T("\n選擇基準標註", "\n选择基准标注", "\nSelect base dimension")) { AllowNone = false };
                    o.SetRejectMessage(Lang.T("\n請選擇線性或對齊標註。", "\n请选择线性或对齐标注。", "\nSelect a linear or aligned dimension."));
                    o.AddAllowedClass(typeof(RotatedDimension), true);
                    o.AddAllowedClass(typeof(AlignedDimension), true);
                    o.Keywords.Add("Point", "P", Lang.T("拾取點(P)", "拾取点(P)", "Point"));
                    PromptEntityResult r = s.Ed.GetEntity(o);
                    if (r.Status == PromptStatus.OK) { baseId = r.ObjectId; return true; }
                    if (r.Status != PromptStatus.Keyword) return false;
                    PromptPointResult p = s.Ed.GetPoint(Lang.T("\n拾取標註線要通過的點", "\n拾取标注线要通过的点", "\nPick a point for the dimension line to pass through"));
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
                        if (i < 0) { s.Print(Lang.T("無法讀取基準標註。", "无法读取基准标注。", "Cannot read the base dimension.")); return; }
                        DimModel b = s.Scene.Scene.Dims[i];
                        dir = b.Dir; point = b.LinePt;
                    }
                    else
                    {
                        // 拾取點沒有方向, 取選中標註中數量最多的方向
                        List<DimModel> lin = dims.Where(d => d.Kind == DimKind.Linear).ToList();
                        if (lin.Count == 0) { s.Print(Lang.T("沒有可對齊的線性標註。", "没有可对齐的线性标注。", "No linear dimensions to align.")); return; }
                        dir = lin.GroupBy(d => lin.First(x => AlignPlanner.Parallel(x.Dir, d.Dir)))
                                 .OrderByDescending(g => g.Count()).First().Key.Dir;
                    }
                    List<LineShift> shifts = AlignPlanner.ToLine(dims, dir, point, out int skipped);
                    var ed = new DimEditor(s.Db, s.Scene);
                    int n = ed.ShiftLines(shifts, s.Scene.Engine, s.Tick);
                    s.Print(Lang.T($"已對齊 {n} 個標註; 已在位 {dims.Count - skipped - shifts.Count} 個; 方向不平行或非線性 {skipped} 個。", $"已对齐 {n} 个标注; 已在位 {dims.Count - skipped - shifts.Count} 个; 方向不平行或非线性 {skipped} 个。", $"Aligned {n}; already in place {dims.Count - skipped - shifts.Count}; not parallel or not linear {skipped}."));
                    s.PrintFailures(ed);
                });
        }
    }
}
