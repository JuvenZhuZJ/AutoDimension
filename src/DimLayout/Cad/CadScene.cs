using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>
    /// 讀取目前空間, 建立核心演算法所需的場景。
    /// 選中的標註立即讀取; 其他標註和圖形先只取外框, 偵測查詢到附近時才讀取內容(見 SceneLoader), 結果與全部讀取相同。
    /// </summary>
    internal sealed class CadScene
    {
        public readonly Scene Scene = new Scene();
        public readonly List<ObjectId> Ids = new List<ObjectId>();   // 與 Scene.Dims 一一對應; 尚未讀取的標註在 Scene.Dims 中是空的佔位
        public DimReader Reader;
        public OverlapEngine Engine;
        public SceneLoader Loader;

        public int Selected, Locked, Unsupported, Hidden, Unreadable;
        /// <summary>空間中的標註和圖形總數(不含選中的標註), 以及其中實際讀取的數量。</summary>
        public int Total => Loader.Total;
        public int Loaded => Loader.Loaded;
        public SortedDictionary<string, int> Ignored => _geo.Ignored;

        private Database _db; private Transaction _tr; private Action _tick;
        private GeometryReader _geo;
        private readonly List<ObjectId> _obstacles = new List<ObjectId>();                          // 與 Scene.Obstacles 一一對應
        private readonly List<(int dim, bool locked)> _picked = new List<(int, bool)>();
        private readonly Dictionary<ObjectId, int> _index = new Dictionary<ObjectId, int>();

        /// <summary>按需讀取可能發生在修改單個標註的巢狀交易中, 所以一律使用最上層的交易。</summary>
        private Transaction Tr => _db.TransactionManager.TopTransaction ?? _tr;

        /// <param name="selection">選中的標註; null 表示目前空間的全部標註。</param>
        /// <param name="focus">可選: 讀完標註後呼叫, 可縮小處理對象, 並返回先讀取障礙物的範圍。</param>
        public static CadScene Build(Transaction tr, Database db, ICollection<ObjectId> selection, LayoutSettings set, Action tick,
                                     Func<CadScene, Box> focus = null)
        {
            using (Perf.Read.Time())
            {
                var cs = new CadScene { Reader = new DimReader(db, set), _db = db, _tr = tr, _tick = tick };
                var layers = new Dictionary<ObjectId, (bool hidden, bool locked, bool obstacle)>();
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt)
                {
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    layers[id] = (l.IsOff || l.IsFrozen, l.IsLocked, set.LayerMatches(l.Name));
                }
                bool LayerHidden(ObjectId id) => layers.TryGetValue(id, out var l) && l.hidden;
                cs._geo = new GeometryReader(() => cs.Tr, LayerHidden);
                cs.Loader = new SceneLoader(cs.LoadDim, cs.LoadObstacle);
                cs.Fill(selection == null ? null : new HashSet<ObjectId>(selection), layers);

                Box region = focus?.Invoke(cs) ?? ChangeScope.Region(cs.Scene.Dims, cs.Scene.Dims.Where(d => d.Target).Select(d => d.Index), set);
                cs.Engine = new OverlapEngine(cs.Scene, cs.Loader);
                cs.Engine.Load(region);
                return cs;
            }
        }

        private void Fill(HashSet<ObjectId> picked, Dictionary<ObjectId, (bool hidden, bool locked, bool obstacle)> layers)
        {
            var later = new List<(int index, bool isDim, Box box)>();
            var space = (BlockTableRecord)_tr.GetObject(_db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                _tick();
                if (!(_tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                bool isPicked = picked == null ? e is Dimension : picked.Contains(id);
                if (isPicked) Selected++;       // 全選可能包含其他配置的標註, 只統計目前空間
                layers.TryGetValue(e.LayerId, out var lay);
                if (!e.Visible || lay.hidden) { if (isPicked) Hidden++; continue; }

                if (e is Dimension)
                {
                    int i = Ids.Count;
                    Ids.Add(id); _index[id] = i;
                    Scene.Dims.Add(new DimModel { Index = i, Kind = DimKind.Other });
                    if (isPicked) _picked.Add((i, lay.locked));
                    else later.Add((i, true, _geo.OuterBox(e)));
                }
                else if (lay.obstacle && !(e is DBPoint) && !(e is Viewport))
                {
                    later.Add((_obstacles.Count, false, _geo.OuterBox(e)));
                    _obstacles.Add(id); Scene.Obstacles.Add(new Obstacle());
                }
            }
            foreach (var (i, locked) in _picked) Scene.Dims[i] = ReadPicked(i, locked, false);
            // AutoCAD 給出的文字外框可能比讀取時算出的略小, 因此留出兩倍字高
            double pad = 2 * Scene.Dims.Where(d => d.HasText).Select(d => d.TextHeight).DefaultIfEmpty(0).Max();
            foreach (var (i, isDim, box) in later) Loader.Add(i, isDim, box.Inflate(pad));
        }

        /// <summary>樣式或字寬改變後重新讀取選中的標註; 其他標註和圖形沒有變, 不必再讀。</summary>
        /// <param name="lockedToo">選中的標註即使在鎖定圖層上也允許修改(只在使用者同意更換樣式之後使用)。</param>
        public void Reread(bool lockedToo)
        {
            using (Perf.Read.Time())
            {
                Locked = Unsupported = Unreadable = 0;
                foreach (var (i, locked) in _picked) { _tick(); Engine.Replace(ReadPicked(i, locked, lockedToo)); }
            }
        }

        private DimModel ReadPicked(int i, bool locked, bool lockedToo)
        {
            _tick();
            var d = (Dimension)Tr.GetObject(Ids[i], OpenMode.ForRead);
            DimModel m = TryRead(i, d);
            if (m == null) { Unreadable++; return new DimModel { Index = i, Kind = DimKind.Other }; }
            if (locked && !lockedToo) Locked++;                    // 鎖定圖層: 不修改, 仍作為障礙物
            else if (!DimReader.IsSupported(d)) Unsupported++;
            else { m.Target = true; m.Movable = m.Kind != DimKind.Other; }
            return m;
        }

        private DimModel TryRead(int i, Dimension d)
        {
            try { return Reader.Read(Tr, d, i); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
        }

        private DimModel LoadDim(int i)
        {
            using (Perf.Read.Time()) { _tick(); return TryRead(i, (Dimension)Tr.GetObject(Ids[i], OpenMode.ForRead)); }
        }

        private void LoadObstacle(int i)
        {
            using (Perf.Read.Time())
            {
                _tick();
                var e = (Entity)Tr.GetObject(_obstacles[i], OpenMode.ForRead);
                var shape = new GeometryReader.Shape();
                _geo.ReadSafe(e, shape);
                if (shape.Segs.Count + shape.Texts.Count == 0) return;
                Obstacle o = Scene.Obstacles[i];
                o.Label = e.GetRXClass().DxfName + "[" + e.Handle + "]";
                o.IsAnnotation = e is Leader || e is MLeader || e is MText || e is DBText || e is Table || e is FeatureControlFrame;
                o.Segs = shape.Segs; o.Texts = shape.Texts;
            }
        }

        /// <summary>取得標註的幾何, 不論是否選中或在附近; 不在目前空間或無法讀取時返回 null。</summary>
        public DimModel ModelOf(ObjectId id)
        {
            if (!_index.TryGetValue(id, out int i)) return null;
            return Scene.Dims[i].Label.Length > 0 ? Scene.Dims[i] : LoadDim(i);     // 佔位沒有名稱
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
