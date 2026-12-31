using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

[assembly: CommandClass(typeof(DimLayout.Commands.FollowCommand))]

namespace DimLayout.Commands
{
    /// <summary>
    /// 自動重排: 圖形移動後, 把屬於它的標註整體移動同樣的距離。只在執行命令時動作。
    /// 1. 圖面開啟後移動過的圖形, MoveTracker 記得舊位置, 不需要任何選擇;
    /// 2. 沒有記錄時(例如上次開啟圖面時移動的), 請使用者選擇該細部的標註, 由測量點與圖形的對應關係推算位移。
    /// </summary>
    public sealed class FollowCommand
    {
        [CommandMethod("DLFOLLOW", CommandHost.Flags)]
        public void Follow() => CommandHost.Run("DLFOLLOW", true, null, Execute, null, s => null);

        /// <summary>舊命令名稱, 以前用來開關背景重排; 現在與 DLFOLLOW 相同。</summary>
        [CommandMethod("DLWATCH", CommandHost.Flags)]
        public void Watch() => Follow();

        private static readonly RXClass DimClass = RXObject.GetClass(typeof(Dimension));

        private static void Execute(Session s)
        {
            HashSet<ObjectId> picked = Picked(s);
            Dictionary<ObjectId, List<V2>> moved = MoveTracker.Moved(s, out int reshaped);
            var space = new Space(s);
            if (moved.Count > 0)
            {
                List<FollowDim> dims = space.Dims(picked);
                var parts = new List<FollowPart>(); var boxes = new List<Box>();
                foreach (KeyValuePair<ObjectId, List<V2>> k in moved)
                {
                    FollowPart p = space.Read(k.Key);
                    if (!(p.Bounds is Box b)) continue;
                    p.Offsets = k.Value; parts.Add(p);
                    foreach (V2 o in k.Value) boxes.Add(new Box(b.MinX - o.X, b.MinY - o.Y, b.MaxX - o.X, b.MaxY - o.Y).Inflate(space.Tol));
                }
                // 只有測量點碰到舊位置範圍的標註才可能需要移動
                dims = dims.Where(d => { s.Tick(); return d.Points.Any(p => boxes.Any(b => b.Contains(new Box(p.X, p.Y, p.X, p.Y)))); }).ToList();
                if (dims.Count > 0)
                {
                    List<FollowPart> still = space.Near(BoxOf(dims).Inflate(space.Tol), moved.ContainsKey);
                    FollowResult r = FollowPlanner.Known(dims, parts, still, space.Tol);
                    if (r.State == FollowState.Moved)
                    {
                        Move(s, space, r);
                        PrintReshaped(s, reshaped);
                        return;
                    }
                }
            }

            // 沒有記錄, 或記錄中的圖形都已跟上
            PrintReshaped(s, reshaped);
            if (picked == null)
            {
                s.Print(Lang.T("開啟此圖面後移動過的圖形, 沒有需要跟隨的標註。", "打开此图纸后移动过的图形, 没有需要跟随的标注。", "No dimensions were left behind by anything moved since this drawing was opened."));
                var o = new PromptSelectionOptions { MessageForAdding = Lang.T("\n如果細部是更早之前移動的, 請選擇它的全部標註(按 Enter 結束)", "\n如果细部是更早之前移动的, 请选择它的全部标注(按回车结束)", "\nIf a detail was moved earlier, select all of its dimensions (or press Enter to finish)") };
                PromptSelectionResult r = s.Ed.GetSelection(o, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "*DIMENSION") }));
                if (r.Status == PromptStatus.Error) return;     // 直接按 Enter
                if (r.Status != PromptStatus.OK) throw new OperationCanceledException();
                picked = new HashSet<ObjectId>(r.Value.GetObjectIds());
            }
            Infer(s, space, space.Dims(picked));
        }

        private static void Infer(Session s, Space space, List<FollowDim> dims)
        {
            FollowResult r = new FollowResult();
            if (dims.Count > 0)
            {
                // 位移不超過細部本身的大小; 更遠時容易對到相鄰的相同細部
                Box b = BoxOf(dims);
                double reach = Math.Max(Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY), 100 * space.Tol);
                r = FollowPlanner.Infer(dims, space.Near(b.Inflate(reach), _ => false), space.Tol, reach);
            }
            switch (r.State)
            {
                case FollowState.Moved: Move(s, space, r); break;
                case FollowState.InPlace: s.Print(Lang.T("選中的標註已經在圖形上, 不需要移動。", "选中的标注已经在图形上, 不需要移动。", "The selected dimensions already match the drawing. Nothing was moved.")); break;
                case FollowState.Unclear: s.Print(Lang.T("附近有幾處都與選中的標註相符, 無法判斷應移到哪裡, 因此沒有移動。", "附近有几处都与选中的标注相符, 无法判断应移到哪里, 因此没有移动。", "The selected dimensions fit the drawing in more than one place, so nothing was moved.")); break;
                default: s.Print(Lang.T("找不到與選中的標註相符的圖形, 因此沒有移動。請只選擇同一個細部的標註。", "找不到与选中的标注相符的图形, 因此没有移动。请只选择同一个细部的标注。", "Nothing nearby matches the selected dimensions, so nothing was moved. Select the dimensions of one detail only.")); break;
            }
        }

        private static void Move(Session s, Space space, FollowResult r)
        {
            int n = 0, locked = 0, failed = 0;
            foreach (var (i, off) in r.Moves)
            {
                s.Tick();
                if (space.IsLocked(i)) { locked++; continue; }
                if (DimEditor.Translate(s, space.Ids[i], off)) n++; else failed++;
            }
            s.Print(Lang.T($"自動重排: {n} 個標註已跟隨圖形移動。", $"自动重排: {n} 个标注已跟随图形移动。", $"Auto Re-layout: {n} dimension(s) moved with the drawing."));
            foreach (var g in r.Moves.GroupBy(m => (Math.Round(m.offset.X, 4), Math.Round(m.offset.Y, 4))).OrderByDescending(g => g.Count()).Take(5))
                s.Print($"  {g.Count()}: X {g.Key.Item1:0.####}, Y {g.Key.Item2:0.####}");
            if (r.Between > 0) s.Print(Lang.T($"  另有 {r.Between} 個標註的一端量在沒有移動的圖形上, 沒有移動。", $"  另有 {r.Between} 个标注的一端量在没有移动的图形上, 没有移动。", $"  {r.Between} more dimension(s) measure to something that didn't move. They were left where they are."));
            if (locked > 0) s.Print(Lang.T($"  鎖定圖層上的 {locked} 個標註沒有移動。", $"  锁定图层上的 {locked} 个标注没有移动。", $"  {locked} dimension(s) on locked layers were not moved."));
            if (failed > 0) s.Print(Lang.T($"  {failed} 個標註移動後數值或測量點不符, 已還原。", $"  {failed} 个标注移动后数值或测量点不符, 已还原。", $"  {failed} dimension(s) failed verification and were put back."));
        }

        private static void PrintReshaped(Session s, int n)
        {
            if (n > 0) s.Print(Lang.T($"  {n} 個圖形旋轉、縮放或拉伸過, 其標註不處理。", $"  {n} 个图形旋转、缩放或拉伸过, 其标注不处理。", $"  {n} object(s) were rotated, scaled or stretched. Their dimensions are not handled."));
        }

        /// <summary>執行前已選中的標註; 沒有時返回 null。</summary>
        private static HashSet<ObjectId> Picked(Session s)
        {
            PromptSelectionResult r = s.Ed.SelectImplied();
            if (r.Status != PromptStatus.OK) return null;
            s.Ed.SetImpliedSelection(new ObjectId[0]);
            var set = new HashSet<ObjectId>(r.Value.GetObjectIds().Where(id => id.ObjectClass.IsDerivedFrom(DimClass)));
            return set.Count > 0 ? set : null;
        }

        private static Box BoxOf(List<FollowDim> dims) => Box.Of(dims.SelectMany(d => d.Points));

        /// <summary>目前空間中的標註和圖形。只讀取測量點和需要的圖形。</summary>
        private sealed class Space
        {
            private readonly Session _s; private readonly GeometryReader _geo;
            private readonly Dictionary<ObjectId, (bool hidden, bool locked)> _layers = new Dictionary<ObjectId, (bool, bool)>();
            private readonly List<(ObjectId id, FollowDim dim, bool locked)> _dims = new List<(ObjectId, FollowDim, bool)>();
            private readonly List<ObjectId> _shapes = new List<ObjectId>();
            public readonly List<ObjectId> Ids = new List<ObjectId>();
            /// <summary>測量點與圖形的允許誤差: 字高的 2%。</summary>
            public readonly double Tol;

            public Space(Session s)
            {
                _s = s;
                foreach (ObjectId id in (LayerTable)s.Tr.GetObject(s.Db.LayerTableId, OpenMode.ForRead))
                {
                    var l = (LayerTableRecord)s.Tr.GetObject(id, OpenMode.ForRead);
                    _layers[id] = (l.IsOff || l.IsFrozen, l.IsLocked);
                }
                _geo = new GeometryReader(() => s.Tr, id => _layers.TryGetValue(id, out var l) && l.hidden);
                var heights = new List<double>();
                foreach (ObjectId id in (BlockTableRecord)s.Tr.GetObject(s.Db.CurrentSpaceId, OpenMode.ForRead))
                {
                    s.Tick();
                    if (!(s.Tr.GetObject(id, OpenMode.ForRead) is Entity e) || !e.Visible) continue;
                    _layers.TryGetValue(e.LayerId, out var lay);
                    if (lay.hidden) continue;
                    if (e is Dimension d)
                    {
                        if (Math.Abs(d.Normal.Z) < 0.9999) continue;
                        V2[] p = DimEditor.MeasuredPoints(d);
                        if (p.Length == 0) continue;
                        _dims.Add((id, new FollowDim(Ids.Count, p), lay.locked)); Ids.Add(id);
                        heights.Add(d.Dimtxt * (d.Dimscale > 1e-9 ? d.Dimscale : 1));
                    }
                    else if (MoveTracker.IsGeometry(e)) _shapes.Add(id);
                }
                heights.Sort();
                Tol = heights.Count == 0 ? 1e-3 : Math.Max(1e-6, 0.02 * heights[heights.Count / 2]);
            }

            public List<FollowDim> Dims(HashSet<ObjectId> only) => _dims.Where(d => only == null || only.Contains(d.id)).Select(d => d.dim).ToList();
            public bool IsLocked(int i) => _dims[i].locked;

            public FollowPart Read(ObjectId id)
            {
                var sh = new GeometryReader.Shape();
                _geo.ReadSafe((Entity)_s.Tr.GetObject(id, OpenMode.ForRead), sh);
                return new FollowPart { Marks = sh.Marks, Segs = sh.Segs };
            }

            /// <summary>範圍內的圖形, 不受設定中的障礙圖層限制。</summary>
            public List<FollowPart> Near(Box box, Func<ObjectId, bool> skip)
            {
                var r = new List<FollowPart>();
                foreach (ObjectId id in _shapes)
                {
                    _s.Tick();
                    if (!skip(id) && _geo.OuterBox((Entity)_s.Tr.GetObject(id, OpenMode.ForRead)).Intersects(box)) r.Add(Read(id));
                }
                return r;
            }
        }
    }
}
