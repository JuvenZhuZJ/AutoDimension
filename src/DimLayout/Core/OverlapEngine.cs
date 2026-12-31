using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    public enum ConflictKind { TextText, TextLine, TextGraphic, LineLine }

    /// <summary>
    /// 一處重疊。同一對物件的同類重疊只計一次。
    /// TextLine: A 是文字所屬標註, B 是線條所屬標註(可以是同一標註的尺寸界線)。
    /// TextGraphic: B 是障礙物下標。其餘兩類 A 小於 B。
    /// </summary>
    public readonly struct Conflict : IEquatable<Conflict>
    {
        public readonly ConflictKind Kind; public readonly int A, B;
        public Conflict(ConflictKind k, int a, int b) { Kind = k; A = a; B = b; }
        public bool Equals(Conflict o) => Kind == o.Kind && A == o.A && B == o.B;
        public override bool Equals(object o) => o is Conflict c && Equals(c);
        public override int GetHashCode() => (((int)Kind * 397) ^ A) * 7919 ^ B;

        /// <summary>這處重疊是否由標註 d 的文字造成(可透過移動 d 的文字解決)。</summary>
        public bool InvolvesTextOf(int d) =>
            Kind == ConflictKind.TextText ? (A == d || B == d) : Kind != ConflictKind.LineLine && A == d;
    }

    /// <summary>重疊偵測引擎。靜態障礙物和標註分別建索引, 標註移動後可增量更新。</summary>
    public sealed class OverlapEngine
    {
        public readonly Scene Scene;
        private readonly SceneLoader _loader;
        private readonly SpatialGrid _static, _dims;
        private readonly List<GridItem>[] _items;
        private readonly List<GridItem> _buf = new List<GridItem>();

        /// <param name="loader">可選: 尚未讀取的圖元, 查詢到所在範圍時才讀取。</param>
        public OverlapEngine(Scene scene, SceneLoader loader = null)
        {
            Scene = scene; _loader = loader;
            double[] h = scene.Dims.Where(d => d.HasText).Select(d => d.TextHeight).OrderBy(x => x).ToArray();
            double cell = h.Length > 0 ? h[h.Length / 2] * 6 : 100;
            _static = new SpatialGrid(cell);
            _dims = new SpatialGrid(cell);
            for (int i = 0; i < scene.Obstacles.Count; i++) InsertStatic(i);
            _items = new List<GridItem>[scene.Dims.Count];
            for (int i = 0; i < _items.Length; i++) Insert(scene.Dims[i]);
        }

        private void InsertStatic(int i)
        {
            foreach (Seg s in Scene.Obstacles[i].Segs) _static.AddSegment(i, s, LineKind.Tail, false);
            foreach (TextArea o in Scene.Obstacles[i].Texts) _static.AddText(i, o.Box, false, o.Parts);
        }

        /// <summary>確保範圍內的圖元都已讀取。每次查詢索引之前都必須呼叫。</summary>
        public void Load(in Box box)
        {
            if (_loader == null || _loader.Covers(box)) return;
            foreach (SceneLoader.Item it in _loader.Take(box))
            {
                if (!it.IsDim) { _loader.ReadObstacle(it.Index); InsertStatic(it.Index); }
                else if (_loader.ReadDim(it.Index) is DimModel d) Replace(d);
            }
        }

        private const double Touch = 0.05;      // 收縮量與字高之比
        private static Obb[] RealText(DimModel d) => TextShape.Place(d.Text, d.TextColumns, Touch * d.TextHeight);

        /// <summary>文字框相交之後, 再看實際輪廓是否相交。a、b 為 null 時表示整個框。</summary>
        private static bool Real(in Obb ta, Obb[] a, in Obb tb, Obb[] b)
        {
            if (a == null && b == null) return true;
            foreach (Obb x in a ?? new[] { ta })
                foreach (Obb y in b ?? new[] { tb })
                    if (Geo.Overlap(x, y)) return true;
            return false;
        }
        private static bool Real(Obb[] a, in Seg s)
        {
            if (a == null) return true;
            foreach (Obb x in a) if (Geo.Overlap(x, s)) return true;
            return false;
        }

        private void Insert(DimModel d)
        {
            var list = new List<GridItem>();
            if (d.HasText) list.Add(_dims.AddText(d.Index, d.Text, true, RealText(d)));
            foreach (DimSeg s in d.Lines) list.Add(_dims.AddSegment(d.Index, s.Seg, s.Kind, true));
            _items[d.Index] = list;
        }

        /// <summary>標註移動後更新模型和索引。</summary>
        public void Replace(DimModel d)
        {
            foreach (GridItem it in _items[d.Index]) _dims.Remove(it);
            Scene.Dims[d.Index] = d;
            Insert(d);
        }

        /// <summary>矩形區域內的靜態圖元。</summary>
        public void QueryStatic(in Box box, List<GridItem> result) { Load(box); _static.Query(box, result); }

        /// <summary>
        /// 求標註 g(可以是假想位置)與其他物件的全部重疊。
        /// gap 為 null: 偵測真實重疊, 文字框收縮 5% 字高以忽略僅僅相切的情況;
        /// 並且只計字元的實際輪廓, 不計堆疊分數旁邊的空白角落;
        /// gap 有值: 整個文字框外擴 gap, 用來檢查候選位置是否留夠間隙。
        /// accept 返回 false 時立即停止並返回 false。
        /// </summary>
        public bool Collect(DimModel g, double? gap, HashSet<Conflict> result, Func<Conflict, bool> accept = null)
        {
            bool Add(Conflict c)
            {
                if (accept != null && !accept(c)) return false;
                result.Add(c);
                return true;
            }
            double Grow(DimModel d) => gap ?? -Touch * d.TextHeight;

            if (g.HasText)
            {
                Obb t = g.Text.Inflate(Grow(g));
                Obb[] tp = gap == null ? RealText(g) : null;
                Box tb = t.Box;
                foreach (DimSeg s in g.Lines)       // 自己的尺寸界線
                    if (s.Kind == LineKind.ExtLine && Geo.Overlap(t, s.Seg) && Real(tp, s.Seg)
                        && !Add(new Conflict(ConflictKind.TextLine, g.Index, g.Index))) return false;

                Load(tb);
                _dims.Query(tb, _buf);
                foreach (GridItem it in _buf)
                {
                    if (it.Owner == g.Index) continue;
                    if (it.IsText)
                    {
                        // 兩邊都收縮/只外擴一側, 與下面"線對別人文字"的處理一致
                        Obb o = gap == null ? it.Obb.Inflate(Grow(Scene.Dims[it.Owner])) : it.Obb;
                        if (Geo.Overlap(t, o) && Real(t, tp, o, gap == null ? it.Parts : null) && !Add(Pair(ConflictKind.TextText, g.Index, it.Owner))) return false;
                    }
                    else if (Geo.Overlap(t, it.Seg) && Real(tp, it.Seg) && !Add(new Conflict(ConflictKind.TextLine, g.Index, it.Owner)))
                        return false;
                }
                _static.Query(tb, _buf);
                foreach (GridItem it in _buf)
                    if ((it.IsText ? Geo.Overlap(t, it.Obb) && Real(t, tp, it.Obb, gap == null ? it.Parts : null) : Geo.Overlap(t, it.Seg) && Real(tp, it.Seg))
                        && !Add(new Conflict(ConflictKind.TextGraphic, g.Index, it.Owner))) return false;
            }

            double eps = 0.05 * g.TextHeight;
            double near = Math.Max(gap ?? 0, eps);
            // 查詢範圍只需覆蓋間隙; 收縮時用原框即可
            double pad = Math.Max(near, gap ?? 0);
            foreach (DimSeg s in g.Lines)
            {
                Box sb = s.Seg.Box.Inflate(pad);
                Load(sb);
                _dims.Query(sb, _buf);
                foreach (GridItem it in _buf)
                {
                    if (it.Owner == g.Index) continue;
                    if (it.IsText)
                    {
                        if (Geo.Overlap(it.Obb.Inflate(Grow(Scene.Dims[it.Owner])), s.Seg) && (gap != null || Real(it.Parts, s.Seg))
                            && !Add(new Conflict(ConflictKind.TextLine, it.Owner, g.Index))) return false;
                    }
                    else if (s.Kind == LineKind.DimLine && it.Kind == LineKind.DimLine
                             && Geo.LinesOverlap(s.Seg, it.Seg, eps, near)
                             && !Add(Pair(ConflictKind.LineLine, g.Index, it.Owner))) return false;
                }
            }
            return true;
        }

        private static Conflict Pair(ConflictKind k, int a, int b) => new Conflict(k, Math.Min(a, b), Math.Max(a, b));

        /// <summary>偵測所有與選中標註有關的重疊, 結果順序穩定。</summary>
        public List<Conflict> DetectAll(Action checkCancel = null)
        {
            var set = new HashSet<Conflict>();
            for (int i = 0; i < Scene.Dims.Count; i++)      // 偵測時可能讀入新的標註, 不能用 foreach
            {
                DimModel d = Scene.Dims[i];
                if (!d.Target) continue;
                checkCancel?.Invoke();
                Collect(d, null, set);
            }
            return set.OrderBy(c => c.A).ThenBy(c => c.Kind).ThenBy(c => c.B).ToList();
        }

        /// <summary>重疊處的高亮框。</summary>
        public List<Obb> Regions(Conflict c)
        {
            DimModel a = Scene.Dims[c.A];
            switch (c.Kind)
            {
                case ConflictKind.TextText: return new List<Obb> { a.Text, Scene.Dims[c.B].Text };
                case ConflictKind.LineLine:
                    double w = 0.3 * a.TextHeight, eps = 0.05 * a.TextHeight;
                    foreach (DimSeg s in a.Lines)
                        foreach (DimSeg t in Scene.Dims[c.B].Lines)
                            if (s.Kind == LineKind.DimLine && t.Kind == LineKind.DimLine
                                && Geo.LinesOverlap(s.Seg, t.Seg, eps, eps)) return new List<Obb> { LineRegion(s.Seg, t.Seg, w) };
                    return new List<Obb> { new Obb(a.LinePt, a.Dir, w, w) };
                default: return new List<Obb> { a.Text };
            }
        }
        private static Obb LineRegion(Seg a, Seg b, double w)
        {
            V2 u = (a.B - a.A).Unit, v = (b.B - b.A).Unit;
            double cross = u.Cross(v);
            if (Math.Abs(cross) >= 2e-3)
                return new Obb(a.A + u * ((b.A - a.A).Cross(v) / cross), u, w * 2, w * 2);
            double s0 = (b.A - a.A).Dot(u), s1 = (b.B - a.A).Dot(u);
            double lo = Math.Max(0, Math.Min(s0, s1)), hi = Math.Min(a.Length, Math.Max(s0, s1));
            return new Obb(a.A + u * ((lo + hi) / 2), u, (hi - lo) / 2 + w, w);
        }
    }
}
