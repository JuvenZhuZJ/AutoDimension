using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>讀取目前空間, 建立核心演算法所需的場景。</summary>
    internal sealed class CadScene
    {
        public readonly Scene Scene = new Scene();
        public readonly List<ObjectId> Ids = new List<ObjectId>();   // 與 Scene.Dims 一一對應
        public DimReader Reader;
        public OverlapEngine Engine;

        public int Selected, Locked, Unsupported, Hidden, Unreadable;
        public SortedDictionary<string, int> Ignored;

        /// <param name="selection">選中的標註; null 表示目前空間的全部標註。</param>
        /// <param name="focus">可選: 讀完標註後呼叫, 可縮小處理對象, 並返回需要讀取障礙物的範圍。</param>
        /// <param name="lockedToo">選中的標註即使在鎖定圖層上也允許修改(只在使用者同意更換樣式之後使用)。</param>
        public static CadScene Build(Transaction tr, Database db, ICollection<ObjectId> selection, LayoutSettings set, Action tick,
                                     Func<CadScene, Box> focus = null, bool lockedToo = false)
        {
            var cs = new CadScene { Reader = new DimReader(db, set) };
            var layers = new Dictionary<ObjectId, (bool hidden, bool locked, bool obstacle)>();
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in lt)
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                layers[id] = (l.IsOff || l.IsFrozen, l.IsLocked, set.LayerMatches(l.Name));
            }
            bool LayerHidden(ObjectId id) => layers.TryGetValue(id, out var l) && l.hidden;
            var geo = new GeometryReader(tr, LayerHidden);
            var picked = selection == null ? null : new HashSet<ObjectId>(selection);
            var rest = new List<Entity>();

            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                tick();
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                bool isPicked = picked == null ? e is Dimension : picked.Contains(id);
                if (isPicked) cs.Selected++;    // 全選可能包含其他配置的標註, 只統計目前空間
                if (!e.Visible || LayerHidden(e.LayerId)) { if (isPicked) cs.Hidden++; continue; }
                layers.TryGetValue(e.LayerId, out var lay);

                if (e is Dimension d)
                {
                    DimModel m = null;
                    try { m = cs.Reader.Read(tr, d, cs.Ids.Count); }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { }
                    if (m == null) { if (isPicked) cs.Unreadable++; continue; }
                    if (isPicked)
                    {
                        if (lay.locked && !lockedToo) cs.Locked++;                    // 鎖定圖層: 不修改, 仍作為障礙物
                        else if (!DimReader.IsSupported(d)) cs.Unsupported++;
                        else { m.Target = true; m.Movable = m.Kind != DimKind.Other; }
                    }
                    cs.Scene.Dims.Add(m); cs.Ids.Add(id);
                    continue;
                }
                if (lay.obstacle) rest.Add(e);
            }

            Box? region = focus?.Invoke(cs);
            foreach (Entity e in rest)
            {
                tick();
                if (region != null && !InRegion(e, region.Value)) continue;
                var shape = new GeometryReader.Shape();
                geo.ReadSafe(e, shape);
                if (shape.Segs.Count + shape.Texts.Count == 0) continue;
                cs.Scene.Obstacles.Add(new Obstacle
                {
                    Label = e.GetRXClass().DxfName + "[" + e.Handle + "]",
                    IsAnnotation = e is Leader || e is MLeader || e is MText || e is DBText || e is Table || e is FeatureControlFrame,
                    Segs = shape.Segs, Texts = shape.Texts
                });
            }
            cs.Ignored = geo.Ignored;
            cs.Engine = new OverlapEngine(cs.Scene);
            return cs;
        }

        /// <summary>
        /// 選中的標註中可以處理的部分: 只取目前空間(全選可能帶到其他配置)、圖層沒有關閉或凍結的。換樣式和收窄文字只處理這些。
        /// </summary>
        public static List<ObjectId> SelectedDims(Transaction tr, Database db, IEnumerable<ObjectId> selection, Action tick)
        {
            var r = new List<ObjectId>();
            foreach (ObjectId id in selection.Distinct())
            {
                tick();
                if (!id.ObjectClass.IsDerivedFrom(DimClass)) continue;
                var d = (Dimension)tr.GetObject(id, OpenMode.ForRead);
                if (d.OwnerId != db.CurrentSpaceId || !d.Visible) continue;
                var l = (LayerTableRecord)tr.GetObject(d.LayerId, OpenMode.ForRead);
                if (!l.IsOff && !l.IsFrozen) r.Add(id);
            }
            return r;
        }
        private static readonly Autodesk.AutoCAD.Runtime.RXClass DimClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Dimension));

        private static bool InRegion(Entity e, Box region)
        {
            try { return GeometryReader.ExtentsBox(e).Box.Intersects(region); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return true; } // 沒有範圍的物件交給後續步驟判斷
        }

        public IEnumerable<DimModel> Movable => Scene.Dims.Where(d => d.Movable);

        private string LineOwner(Conflict c) => c.A == c.B ? Lang.T("自己的尺寸界線", "自己的尺寸界线", "its own extension line") : Scene.Dims[c.B].Label;

        public string Describe(Conflict c)
        {
            string a = Scene.Dims[c.A].Label;
            switch (c.Kind)
            {
                case ConflictKind.TextText: return Lang.T($"文字-文字  {a} 與 {Scene.Dims[c.B].Label}", $"文字-文字  {a} 与 {Scene.Dims[c.B].Label}", $"Text-text  {a} and {Scene.Dims[c.B].Label}");
                case ConflictKind.TextLine: return Lang.T($"文字-標註線/界線  {a} 的文字與 {LineOwner(c)}", $"文字-标注线/界线  {a} 的文字与 {LineOwner(c)}",
                    $"Text-dim/extension line  text of {a} and {LineOwner(c)}");
                case ConflictKind.TextGraphic: return Lang.T($"文字-圖形  {a} 與 {Scene.Obstacles[c.B].Label}", $"文字-图形  {a} 与 {Scene.Obstacles[c.B].Label}", $"Text-geometry  {a} and {Scene.Obstacles[c.B].Label}");
                default: return Lang.T($"標註線-標註線  {a} 與 {Scene.Dims[c.B].Label}", $"标注线-标注线  {a} 与 {Scene.Dims[c.B].Label}", $"Dim line-dim line  {a} and {Scene.Dims[c.B].Label}");
            }
        }
    }
}
