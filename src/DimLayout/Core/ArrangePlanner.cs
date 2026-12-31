using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    public sealed class ArrangeResult
    {
        public List<LineShift> Shifts = new List<LineShift>();
        public int Clusters;        // 整理的標註組數
        public int Widened;         // 因文字較高而加大排距的組數
    }

    /// <summary>
    /// 標註整理:
    /// 1. 按方向(誤差 0.1 度內)和所在側分組;
    /// 2. 沿線方向、法向範圍都相接的標註歸為一簇, 從而把不同視圖分開;
    /// 3. 目前共線且首尾相接的連續標註視為一個整體(鏈);
    /// 4. 按鏈內最大單個尺寸、再按總跨度從小到大放置, 與內側各排跨度重疊時放到更外一排;
    /// 5. 首排從圖形外邊界起算, 各排等距。
    /// </summary>
    public static class ArrangePlanner
    {
        private sealed class Chain
        {
            public List<DimModel> Dims = new List<DimModel>();
            public double Lo, Hi, MaxSingle; public int Row;
        }

        public static (double lo, double hi) Span(DimModel d, V2 u)
        {
            double a = d.P1.Dot(u), b = d.P2.Dot(u);
            return (Math.Min(a, b), Math.Max(a, b));
        }

        public static List<List<DimModel>> GroupByDirectionAndSide(IEnumerable<DimModel> dims)
        {
            var groups = new List<List<DimModel>>();
            foreach (DimModel d in dims.Where(x => x.Kind == DimKind.Linear))
            {
                List<DimModel> g = groups.FirstOrDefault(x =>
                    AlignPlanner.Parallel(x[0].Dir, d.Dir) && x[0].Outward.Dot(d.Outward) > 0);
                if (g == null) groups.Add(g = new List<DimModel>());
                g.Add(d);
            }
            return groups;
        }

        public static ArrangeResult Plan(IEnumerable<DimModel> dims, OverlapEngine engine, LayoutSettings s,
                                         Action checkCancel = null)
        {
            var res = new ArrangeResult();
            foreach (List<DimModel> g in GroupByDirectionAndSide(dims))
            {
                V2 u = AlignPlanner.Canonical(g[0].Dir), n = g[0].Outward;
                foreach (List<DimModel> c in Clusters(g, u, n, s))
                {
                    checkCancel?.Invoke();
                    PlanCluster(c, u, n, engine, s, res);
                }
            }
            return res;
        }

        /// <summary>全部標註組(方向、側、視圖都相同的標註)。</summary>
        public static IEnumerable<List<DimModel>> AllClusters(IEnumerable<DimModel> dims, LayoutSettings s) =>
            GroupByDirectionAndSide(dims).SelectMany(g => Clusters(g, AlignPlanner.Canonical(g[0].Dir), g[0].Outward, s));

        private static List<List<DimModel>> Clusters(List<DimModel> g, V2 u, V2 n, LayoutSettings s)
        {
            int count = g.Count;
            var parent = Enumerable.Range(0, count).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }

            var span = g.Select(d => Span(d, u)).ToArray();
            var lo = new double[count]; var hi = new double[count];
            for (int i = 0; i < count; i++)
            {
                lo[i] = Math.Min(g[i].P1.Dot(n), g[i].P2.Dot(n));
                hi[i] = Math.Max(g[i].LinePt.Dot(n), Math.Max(g[i].P1.Dot(n), g[i].P2.Dot(n)));
            }
            // 按起點排序後掃描, 只比較沿線方向相接的標註
            int[] order = Enumerable.Range(0, count).OrderBy(i => span[i].lo).ToArray();
            for (int a = 0; a < count; a++)
            {
                int i = order[a];
                double reach = span[i].hi + 2 * s.RowSpacing * g[i].Scale;
                for (int b = a + 1; b < count && span[order[b]].lo <= reach; b++)
                {
                    int j = order[b];
                    if (lo[i] <= hi[j] && lo[j] <= hi[i]) parent[Find(i)] = Find(j);
                }
            }
            return Enumerable.Range(0, count).GroupBy(Find).Select(x => x.Select(i => g[i]).ToList()).ToList();
        }

        private static void PlanCluster(List<DimModel> c, V2 u, V2 n, OverlapEngine engine, LayoutSettings s, ArrangeResult res)
        {
            double scale = c.Max(d => d.Scale), h = c.Max(d => d.TextHeight), eps = 0.25 * h;
            List<Chain> chains = BuildChains(c, u, n, eps);

            // 小尺寸在內, 總尺寸在外。跨度相同時, 單個尺寸更大的(總尺寸)排後面
            var placed = new List<Chain>();
            foreach (Chain ch in chains.OrderBy(x => Math.Round(x.MaxSingle / eps)).ThenBy(x => x.Hi - x.Lo).ThenBy(x => x.Lo))
            {
                ch.Row = 0;
                foreach (Chain p in placed)
                    if (Math.Min(p.Hi, ch.Hi) - Math.Max(p.Lo, ch.Lo) > eps) ch.Row = Math.Max(ch.Row, p.Row + 1);
                placed.Add(ch);
            }

            double edge = FindEdge(c, u, n, engine, s.FirstRow * scale, eps);
            double spacing = s.RowSpacing * scale;
            // 公差等多行文字比排距還高時, 加大本組排距, 但各排仍然相等
            double need = c.Where(d => d.HasText).Select(d => 2 * d.Text.Radius(n)).DefaultIfEmpty(0).Max() + s.TextGap * scale;
            // 文字在標註線內側時(例如下方標註的文字在線上方), 首排要留出文字高度, 否則文字會壓在圖形上
            double first = s.FirstRow * scale;
            foreach (DimModel d in c)
            {
                if (!d.HasText) continue;
                double r = d.Text.Radius(n), side = (d.Text.C - d.LinePt).Dot(n);
                if (Math.Abs(side) <= 2 * r) first = Math.Max(first, r - side + s.TextGap * scale);  // 已被引線拉遠的文字不計
            }
            bool rowsStacked = placed.Any(x => x.Row > 0);
            if (rowsStacked && c.All(d => !d.HasText || Math.Abs(d.Text.U.Dot(n)) < 0.02) && need > spacing)
            {
                spacing = need; res.Widened++;
            }
            res.Clusters++;
            foreach (Chain ch in placed)
                foreach (DimModel d in ch.Dims)
                {
                    double k = edge + first + ch.Row * spacing - d.LinePt.Dot(n);
                    if (Math.Abs(k) > 1e-6) res.Shifts.Add(new LineShift(d.Index, n * k));
                }
        }

        /// <summary>共線且首尾相接的標註連成鏈。</summary>
        private static List<Chain> BuildChains(List<DimModel> c, V2 u, V2 n, double eps)
        {
            var chains = new List<Chain>();
            var used = new HashSet<DimModel>();
            List<DimModel> sorted = c.OrderBy(d => Span(d, u).lo).ThenBy(d => Span(d, u).hi).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                if (!used.Add(sorted[i])) continue;
                var (lo, hi) = Span(sorted[i], u);
                var ch = new Chain { Lo = lo, Hi = hi, MaxSingle = hi - lo };
                ch.Dims.Add(sorted[i]);
                double v = sorted[i].LinePt.Dot(n);
                for (int j = i + 1; j < sorted.Count; j++)
                {
                    var (a, b) = Span(sorted[j], u);
                    if (a > ch.Hi + eps) break;
                    if (used.Contains(sorted[j]) || Math.Abs(a - ch.Hi) > eps || b - a < 1e-9
                        || Math.Abs(sorted[j].LinePt.Dot(n) - v) > eps) continue;
                    used.Add(sorted[j]);
                    ch.Dims.Add(sorted[j]); ch.Hi = b; ch.MaxSingle = Math.Max(ch.MaxSingle, b - a);
                }
                chains.Add(ch);
            }
            return chains;
        }

        /// <summary>
        /// 求本組跨度內圖形的外邊界: 從最外側測量點出發, 向外吸收間隔不超過首排距離的圖形。
        /// 伸到目前最外側標註線以外的圖形(軸線、圖框等)不算, 避免標註被推到圖框外。
        /// </summary>
        private static double FindEdge(List<DimModel> c, V2 u, V2 n, OverlapEngine engine, double reach, double eps)
        {
            double edge = c.Max(d => Math.Max(d.P1.Dot(n), d.P2.Dot(n)));
            double cap = c.Max(d => d.LinePt.Dot(n)) - 1e-6;
            if (cap <= edge) return edge;
            double lo = c.Min(d => Span(d, u).lo) + eps * 0.1, hi = c.Max(d => Span(d, u).hi) - eps * 0.1;
            if (hi <= lo) return edge;

            var items = new List<GridItem>();
            V2 P(double a, double b) => u * a + n * b;
            engine.QueryStatic(Box.Of(new[] { P(lo, edge), P(hi, edge), P(lo, cap), P(hi, cap) }), items);
            var ranges = new List<(double min, double max)>();
            foreach (GridItem it in items)
            {
                if (it.IsText || engine.Scene.Obstacles[it.Owner].IsAnnotation) continue;
                double a = it.Seg.A.Dot(u), b = it.Seg.B.Dot(u), va = it.Seg.A.Dot(n), vb = it.Seg.B.Dot(n);
                if (a > b) { (a, b) = (b, a); (va, vb) = (vb, va); }
                if (b < lo || a > hi) continue;
                if (b - a > 1e-9)
                {
                    double k = (vb - va) / (b - a), v0 = va, a0 = a;
                    va = v0 + k * (Math.Max(a, lo) - a0); vb = v0 + k * (Math.Min(b, hi) - a0);
                }
                double max = Math.Max(va, vb);
                if (max > edge && max < cap) ranges.Add((Math.Min(va, vb), max));
            }
            foreach (var r in ranges.OrderBy(r => r.min))
            {
                if (r.min > edge + reach) break;
                edge = Math.Max(edge, r.max);
            }
            return edge;
        }
    }
}
