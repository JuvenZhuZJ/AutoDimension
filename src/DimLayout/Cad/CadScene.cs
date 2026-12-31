using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>读取当前空间, 建立核心算法所需的场景。</summary>
    internal sealed class CadScene
    {
        public readonly Scene Scene = new Scene();
        public readonly List<ObjectId> Ids = new List<ObjectId>();   // 与 Scene.Dims 一一对应
        public DimReader Reader;
        public OverlapEngine Engine;

        public int Selected, Locked, Unsupported, Hidden, Unreadable;
        public SortedDictionary<string, int> Ignored;

        public static CadScene Build(Transaction tr, Database db, ICollection<ObjectId> selection, LayoutSettings set, Action tick)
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
            var picked = new HashSet<ObjectId>(selection);

            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                tick();
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                bool isPicked = picked.Contains(id);
                if (isPicked) cs.Selected++;    // 全选可能包含其他布局的标注, 只统计当前空间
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
                        if (lay.locked) cs.Locked++;                    // 锁定图层: 不修改, 仍作为障碍物
                        else if (!DimReader.IsSupported(d)) cs.Unsupported++;
                        else { m.Target = true; m.Movable = m.Kind != DimKind.Other; }
                    }
                    cs.Scene.Dims.Add(m); cs.Ids.Add(id);
                    continue;
                }
                if (!lay.obstacle) continue;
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

        public IEnumerable<DimModel> Movable => Scene.Dims.Where(d => d.Movable);

        public string Describe(Conflict c)
        {
            string a = Scene.Dims[c.A].Label;
            switch (c.Kind)
            {
                case ConflictKind.TextText: return $"文字-文字  {a} 与 {Scene.Dims[c.B].Label}";
                case ConflictKind.TextLine: return $"文字-标注线/界线  {a} 的文字与 {(c.A == c.B ? "自己的尺寸界线" : Scene.Dims[c.B].Label)}";
                case ConflictKind.TextGraphic: return $"文字-图形  {a} 与 {Scene.Obstacles[c.B].Label}";
                default: return $"标注线-标注线  {a} 与 {Scene.Dims[c.B].Label}";
            }
        }
    }
}
