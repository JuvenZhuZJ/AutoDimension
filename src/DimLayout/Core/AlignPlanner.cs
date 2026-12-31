using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>某個標註的標註線沿法向的平移量。</summary>
    public readonly struct LineShift
    {
        public readonly int Dim; public readonly V2 Delta;
        public LineShift(int dim, V2 delta) { Dim = dim; Delta = delta; }
    }

    /// <summary>對齊規劃: 只沿標註線法向平移, 不改變測量方向和測量點。</summary>
    public static class AlignPlanner
    {
        /// <summary>方向平行的允許誤差, 約 0.1 度。</summary>
        public const double ParallelTol = 1.75e-3;

        public static bool Parallel(V2 a, V2 b) => Math.Abs(a.Unit.Cross(b.Unit)) < ParallelTol;

        /// <summary>把方向規範到 [0,180) 度, 使同向標註可以比較。</summary>
        public static V2 Canonical(V2 d)
        {
            d = d.Unit;
            return d.Y < -1e-6 || (Math.Abs(d.Y) <= 1e-6 && d.X < 0) ? -d : d;
        }

        /// <summary>把與 dir 平行的線性標註移到過 through 點的直線上。</summary>
        public static List<LineShift> ToLine(IEnumerable<DimModel> dims, V2 dir, V2 through, out int skipped)
        {
            var res = new List<LineShift>();
            skipped = 0;
            foreach (DimModel d in dims)
            {
                if (d.Kind != DimKind.Linear || !Parallel(d.Dir, dir)) { skipped++; continue; }
                V2 n = d.Dir.Perp;
                double k = (through - d.LinePt).Dot(n);
                if (Math.Abs(k) > 1e-6) res.Add(new LineShift(d.Index, n * k));
            }
            return res;
        }

        /// <summary>
        /// 一鍵處理用: 同方向、同側、標註線只差不到半個排距且沿線方向相距不遠的標註, 對齊到最外側那條。
        /// </summary>
        public static List<LineShift> SnapRows(IEnumerable<DimModel> dims, LayoutSettings s)
        {
            var res = new List<LineShift>();
            foreach (List<DimModel> g in ArrangePlanner.GroupByDirectionAndSide(dims))
            {
                V2 u = Canonical(g[0].Dir), n = g[0].Outward;
                List<DimModel> rest = g.OrderByDescending(d => d.LinePt.Dot(n)).ToList();
                while (rest.Count > 0)
                {
                    DimModel head = rest[0];
                    double v = head.LinePt.Dot(n), tol = 0.5 * s.RowSpacing * head.Scale, reach = s.MaxMove * head.Scale;
                    // 沿線方向逐個擴展, 避免把遠處另一個視圖的標註拉過來
                    var row = new List<DimModel> { head };
                    var (lo, hi) = ArrangePlanner.Span(head, u);
                    bool grown = true;
                    while (grown)
                    {
                        grown = false;
                        foreach (DimModel d in rest)
                        {
                            if (row.Contains(d) || v - d.LinePt.Dot(n) >= tol) continue;
                            var (a, b) = ArrangePlanner.Span(d, u);
                            if (a > hi + reach || b < lo - reach) continue;
                            row.Add(d); lo = Math.Min(lo, a); hi = Math.Max(hi, b); grown = true;
                        }
                    }
                    foreach (DimModel d in row)
                    {
                        double k = v - d.LinePt.Dot(n);
                        if (Math.Abs(k) > 1e-6) res.Add(new LineShift(d.Index, n * k));
                    }
                    rest.RemoveAll(row.Contains);
                }
            }
            return res;
        }
    }
}
