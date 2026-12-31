using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>
    /// 標註線畫在圖形內部的標註, 若與圖形外某一側的選中標註首尾相接, 應與它們同排。
    /// 只在同時符合以下條件時換側: 標註線在它自己的跨度內被同一圖形的輪廓包在裡面; 相接的標註在相反的一側, 而且標註線在輪廓之外。
    /// 單獨畫在圖形內部的標註(沒有相接的)保持不變。
    /// </summary>
    public static class SideFixer
    {
        private const int MaxSegs = 5000;

        /// <summary>返回規劃用的模型: 需要換側的已移到相接標註的那條線上, 其餘原樣。</summary>
        public static List<DimModel> Fix(List<DimModel> dims, OverlapEngine engine, Action checkCancel = null)
        {
            var res = new List<DimModel>(dims);
            List<int> linear = Enumerable.Range(0, res.Count).Where(i => res[i].Kind == DimKind.Linear).ToList();
            for (bool again = true; again;)     // 換側後的標註又可能與另一個相接
            {
                again = false;
                foreach (int i in linear)
                {
                    DimModel d = res[i];
                    if (!ReferenceEquals(d, dims[i])) continue;     // 每個標註最多換一次
                    checkCancel?.Invoke();
                    DimModel to = linear.Select(k => res[k]).Where(x => x != d && Meets(d, x)).OrderBy(x => (x.LinePt - d.LinePt).Dot(x.Outward)).FirstOrDefault(x => Inside(d, x, engine));
                    if (to == null) continue;
                    res[i] = d.Simulate(new Move(0, 0, (to.LinePt - d.LinePt).Dot(d.Outward), TextMode.Keep));
                    again = true;
                }
            }
            return res;
        }

        /// <summary>平行、朝向相反, 並且沿線方向首尾相接。</summary>
        private static bool Meets(DimModel d, DimModel x)
        {
            if (!AlignPlanner.Parallel(d.Dir, x.Dir) || d.Outward.Dot(x.Outward) >= 0) return false;
            var (a, b) = ArrangePlanner.Span(d, d.Dir); var (p, q) = ArrangePlanner.Span(x, d.Dir);
            double eps = 0.25 * Math.Max(d.TextHeight, x.TextHeight);
            return (Math.Abs(a - q) <= eps || Math.Abs(b - p) <= eps) && Math.Min(b, q) - Math.Max(a, p) <= eps;
        }

        private static bool Inside(DimModel d, DimModel x, OverlapEngine engine)
        {
            double tol = 0.05 * d.TextHeight; V2 n = d.Outward;
            List<Seg> shape = Outline(new[] { d.P1, d.P2, x.P1, x.P2 }, engine, tol);
            if (shape.Count == 0) return false;
            double line = d.LinePt.Dot(n), other = x.LinePt.Dot(n);
            var (own, far) = (Range(shape, d, n), Range(shape, x, n));
            if (own == null || far == null) return false;
            return line < own.Value.hi - tol && line > own.Value.lo + tol           // 自己的線在輪廓裡面
                && other < far.Value.lo + tol                                       // 相接標註的線在輪廓外, 而且在相反的一側
                && Math.Min(x.P1.Dot(n), x.P2.Dot(n)) >= far.Value.lo - tol;
        }

        /// <summary>輪廓在標註跨度內沿 n 的範圍。</summary>
        private static (double lo, double hi)? Range(List<Seg> shape, DimModel d, V2 n)
        {
            V2 u = d.Dir; var (a, b) = ArrangePlanner.Span(d, u);
            double pad = 0.01 * (b - a), lo = double.MaxValue, hi = double.MinValue; a += pad; b -= pad;
            foreach (Seg s in shape)
            {
                double p = s.A.Dot(u), q = s.B.Dot(u), v = s.A.Dot(n), w = s.B.Dot(n);
                if (p > q) { (p, q) = (q, p); (v, w) = (w, v); }
                if (q < a || p > b) continue;
                if (q - p > 1e-9)
                {
                    double k = (w - v) / (q - p), v0 = v, p0 = p;
                    v = v0 + k * (Math.Max(p, a) - p0); w = v0 + k * (Math.Min(q, b) - p0);
                }
                lo = Math.Min(lo, Math.Min(v, w)); hi = Math.Max(hi, Math.Max(v, w));
            }
            return hi < lo ? ((double, double)?)null : (lo, hi);
        }

        /// <summary>從測量點碰到的線條出發, 逐條找出相連的線條。圖框等不相連的圖形因此不會算在內。</summary>
        private static List<Seg> Outline(V2[] from, OverlapEngine engine, double tol)
        {
            var found = new HashSet<GridItem>(); var queue = new Queue<GridItem>(); var buf = new List<GridItem>();
            void Add(Seg s)
            {
                engine.QueryStatic(s.Box.Inflate(tol), buf);
                foreach (GridItem it in buf)
                    if (!it.IsText && !engine.Scene.Obstacles[it.Owner].IsAnnotation && !found.Contains(it) && Touch(s, it.Seg, tol)) { found.Add(it); queue.Enqueue(it); }
            }
            foreach (V2 p in from) Add(new Seg(p, p));
            while (queue.Count > 0 && found.Count < MaxSegs) Add(queue.Dequeue().Seg);
            return found.Count >= MaxSegs ? new List<Seg>() : found.Select(x => x.Seg).ToList();     // 太複雜, 不作判斷
        }
        private static bool Touch(Seg a, Seg b, double tol)
        {
            if (Geo.Distance(b, a.A) <= tol || Geo.Distance(b, a.B) <= tol || Geo.Distance(a, b.A) <= tol || Geo.Distance(a, b.B) <= tol) return true;
            V2 u = a.B - a.A, w = b.B - b.A, d = b.A - a.A; double c = u.Cross(w);
            if (Math.Abs(c) < 1e-12) return false;
            double t = d.Cross(w) / c, k = d.Cross(u) / c;
            return t >= 0 && t <= 1 && k >= 0 && k <= 1;
        }
    }
}
