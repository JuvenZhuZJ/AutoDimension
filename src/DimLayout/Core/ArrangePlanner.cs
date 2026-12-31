using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    public sealed class ArrangeResult
    {
        /// <summary>每個要改動的標註的整體移動(標註線外移和文字位置)。</summary>
        public List<(int dim, Move move)> Moves = new List<(int, Move)>();
        public int Clusters;        // 整理的標註組數
        public int Widened;         // 因文字較高而加大排距的組數
    }

    /// <summary>
    /// 標註整理:
    /// 1. 按方向(誤差 0.1 度內)和所在側分組;
    /// 2. 沿線方向、法向範圍都相接的標註歸為一簇, 從而把不同視圖分開;
    /// 3. 目前共線且首尾相接的連續標註視為一個整體(鏈);
    /// 4. 按鏈內最大單個尺寸、再按總跨度從小到大放置, 與內側各排跨度重疊時放到更外一排;
    /// 5. 首排從圖形外邊界起算, 各排等距; 距離至少能容納兩排之間的文字;
    /// 0. 標註線畫在圖形內部、又與另一側的標註首尾相接時, 先移到那一側(見 SideFixer);
    /// 6. 文字留在自己的標註線旁(見 RowText); 同排確實放不下時, 把該標註移到新的一排。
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

        /// <param name="onlyBad">只處理有重疊或文字已遠離標註線的組, 而且標註線只外移不內移(避讓用)。</param>
        /// <param name="noWorse">重新排距用: 處理所有組, 標註線可以內移, 但某組的重疊會變多時該組不動。</param>
        public static ArrangeResult Plan(IEnumerable<DimModel> dims, OverlapEngine engine, LayoutSettings s,
                                         Action checkCancel = null, bool onlyBad = false, bool noWorse = false)
        {
            HashSet<int> bad = null;
            if (onlyBad)
            {
                bad = new HashSet<int>();
                foreach (Conflict c in engine.DetectAll(checkCancel)) { bad.Add(c.A); if (c.Kind != ConflictKind.TextGraphic) bad.Add(c.B); }
            }
            var res = new ArrangeResult();
            var undo = new List<DimModel>();
            var trial = new List<(List<DimModel> dims, ArrangeResult part, int before)>();
            foreach (List<DimModel> g in GroupByDirectionAndSide(onlyBad ? dims : SideFixer.Fix(dims.ToList(), engine, checkCancel)))
            {
                V2 u = AlignPlanner.Canonical(g[0].Dir), n = g[0].Outward;
                foreach (List<DimModel> c in Clusters(g, u, n, s))
                {
                    checkCancel?.Invoke();
                    if (!onlyBad && !noWorse) { PlanCluster(c, u, n, engine, s, res, false); continue; }

                    bool unclear = !onlyBad || Cramped(c, u, n) || c.Select(d => RowText.Measure(d, u, n)).Any(i => RowText.Strayed(i) || RowText.Flipped(i));
                    if (onlyBad && !unclear && !c.Any(d => bad.Contains(d.Index))) continue;
                    var part = new ArrangeResult();
                    PlanCluster(c, u, n, engine, s, part, onlyBad);
                    if (noWorse) { trial.Add((c.Select(d => engine.Scene.Dims[d.Index]).ToList(), part, CountConflicts(c, engine))); continue; }
                    // 先在索引中試放: 重疊沒有減少(原本就難以辨認的組: 反而增加)時不採用
                    int before = CountConflicts(c, engine);
                    foreach (var (i, m) in part.Moves) engine.Replace(engine.Scene.Dims[i].Simulate(m));
                    int after = CountConflicts(c, engine);
                    if (after < before || (unclear && after == before))
                    {
                        undo.AddRange(c);
                        res.Moves.AddRange(part.Moves); res.Clusters++; res.Widened += part.Widened;
                    }
                    else foreach (DimModel d in c) engine.Replace(d);
                }
            }
            // 重新排距: 各側的標註會同時移動, 所以一起試放再判斷。單獨試放時, 會被其他側還沒移走的標註誤判為變差。
            // 仍有重疊變多的組, 從增加最多的開始逐組放棄
            foreach (var t in trial) foreach (var (i, m) in t.part.Moves) engine.Replace(engine.Scene.Dims[i].Simulate(m));
            while (trial.Count > 0)
            {
                checkCancel?.Invoke();
                var worst = trial.Select(t => (t, more: CountConflicts(t.dims, engine) - t.before)).OrderByDescending(x => x.more).First();
                if (worst.more <= 0) break;
                foreach (DimModel d in worst.t.dims) engine.Replace(d);
                trial.Remove(worst.t);
            }
            foreach (var t in trial)
            {
                undo.AddRange(t.dims);
                res.Moves.AddRange(t.part.Moves); res.Clusters++; res.Widened += t.part.Widened;
            }
            foreach (DimModel d in undo) engine.Replace(d);     // 規劃不改變場景
            return res;
        }

        private static int CountConflicts(List<DimModel> c, OverlapEngine engine)
        {
            var t = new HashSet<Conflict>();
            foreach (DimModel d in c) engine.Collect(engine.Scene.Dims[d.Index], null, t);
            return t.Count;
        }

        /// <summary>標註線幾乎貼著測量點(尺寸界線太短), 或跨度重疊的兩排靠得太近。</summary>
        private static bool Cramped(List<DimModel> c, V2 u, V2 n)
        {
            double V(DimModel d) => d.LinePt.Dot(n);
            if (c.Any(d => V(d) - Math.Max(d.P1.Dot(n), d.P2.Dot(n)) < 0.8 * d.TextHeight)) return true;
            List<DimModel> o = c.OrderBy(V).ToList();
            for (int i = 0; i < o.Count; i++)
                for (int j = i + 1; j < o.Count && V(o[j]) - V(o[i]) < o[i].TextHeight; j++)
                {
                    if (V(o[j]) - V(o[i]) < 0.05 * o[i].TextHeight) continue;   // 同一排
                    var (a, b) = Span(o[i], u); var (x, y) = Span(o[j], u);
                    if (Math.Min(b, y) - Math.Max(a, x) > 0.25 * o[i].TextHeight) return true;
                }
            return false;
        }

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

        private static void PlanCluster(List<DimModel> c, V2 u, V2 n, OverlapEngine engine, LayoutSettings s, ArrangeResult res, bool outwardOnly)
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

            var rows = new List<List<RowText.Item>>();
            for (int k = placed.Max(x => x.Row); k >= 0; k--)
                rows.Insert(0, placed.Where(x => x.Row == k).SelectMany(x => x.Dims).Select(d => RowText.Measure(d, u, n)).ToList());
            var slots = new Dictionary<RowText.Item, RowText.Slot>();
            for (int k = 0; k < rows.Count; k++)
            {
                List<RowText.Item> failed = RowText.Place(rows[k], rows.Skip(k + 1).SelectMany(x => x).ToList(), s.TextGap * scale, slots);
                if (failed.Count == 0 || failed.Count == rows[k].Count) continue;
                // 文字放不下的標註移到緊接的新一排, 本排重新安排(新一排的尺寸界線會穿過本排)
                rows[k].RemoveAll(failed.Contains);
                rows.Insert(k + 1, failed);
                k--;
            }

            // 相鄰兩排之間要容納內排朝外的文字和外排朝內的文字; 各排等距
            double Inner(List<RowText.Item> r) => r.Select(i => slots.TryGetValue(i, out var t) ? Math.Max(0, i.R - t.Side) : 0).DefaultIfEmpty(0).Max();
            double Outer(List<RowText.Item> r) => r.Select(i => Math.Max(i.Stub, slots.TryGetValue(i, out var t) ? t.Side + i.R : 0)).DefaultIfEmpty(0).Max();
            double gap = Math.Max(s.TextGap * scale, 0.3 * h), spacing = s.RowSpacing * scale;
            double first = Math.Max(s.FirstRow * scale, Inner(rows[0]) + gap);
            for (int k = 1; k < rows.Count; k++) spacing = Math.Max(spacing, Outer(rows[k - 1]) + Inner(rows[k]) + gap);
            if (rows.Count > 1 && spacing > s.RowSpacing * scale + 1e-9) res.Widened++;
            res.Clusters++;

            double line = edge + first;
            foreach (List<RowText.Item> r in rows)
            {
                // 避讓時不把標註線往裡拉; 同一排取同一位置, 保持對齊
                if (outwardOnly) line = Math.Max(line, r.Max(i => i.Dim.LinePt.Dot(n)));
                foreach (RowText.Item i in r)
                {
                    // 換側的標註在規劃中使用換側後的模型, 移動量則相對於它目前的位置和朝向
                    DimModel at = engine.Scene.Dims[i.Dim.Index];
                    double off = (line - at.LinePt.Dot(n)) * Math.Sign(at.Outward.Dot(n)), along = 0, across = 0;
                    if (slots.TryGetValue(i, out var t))
                    {
                        along = (t.Along - i.Along) * Math.Sign(i.Dim.Dir.Dot(u)); across = (t.Side - i.Side) * Math.Sign(i.Dim.Dir.Perp.Dot(n));
                    }
                    double tiny = 0.05 * i.H;   // 看不出差別的微調不做, 重複執行時結果不變
                    if (Math.Abs(along) < tiny) along = 0;
                    if (Math.Abs(across) < tiny) across = 0;
                    if (Math.Abs(off) < 1e-6) off = 0;
                    if (off != 0 || along != 0 || across != 0)
                        res.Moves.Add((i.Dim.Index, new Move(along, across, off, across != 0 ? TextMode.Free : TextMode.Keep)));
                }
                line += spacing;
            }
        }

        /// <summary>
        /// 把方案寫入圖面。文字的移動不被 AutoCAD 接受(出錯, 或結果與方案相差較大)時, 依次改用自由移動、由 AutoCAD 重新擺放文字、
        /// 只移動標註線。不論文字結果如何, 標註線都要到位, 否則整排會散開。返回移動的標註數量。
        /// </summary>
        public static int Execute(ArrangeResult plan, OverlapEngine engine, IMoveApplier ap, Action checkCancel = null)
        {
            int n = 0;
            foreach (var (i, m) in plan.Moves)
            {
                checkCancel?.Invoke();
                DimModel o = engine.Scene.Dims[i];
                DimModel Try(Move k, Func<DimModel, bool> good)
                {
                    DimModel g = ap.Apply(o, k);
                    if (g == null || good(g)) return g;
                    ap.Reject();
                    return null;
                }
                bool InLine(DimModel g) => LineMatches(g, o.Simulate(m));
                DimModel real = Try(m, g => Matches(g, o.Simulate(m)));
                if (real == null && m.MovesText && o.Kind == DimKind.Linear)
                {
                    if (m.Mode == TextMode.Keep) real = Try(new Move(m.Along, m.Across, m.Offset, TextMode.Free), g => Matches(g, o.Simulate(m)));
                    // 原來離自己的箭頭很遠的文字, 至少應回到箭頭旁
                    if (real == null && RowText.Strayed(RowText.Measure(o, o.Dir, o.Outward)))
                        real = Try(new Move(0, 0, m.Offset, TextMode.Reset), g => InLine(g) && !RowText.Strayed(RowText.Measure(g, g.Dir, g.Outward)));
                }
                if (real == null && m.Offset != 0) real = Try(new Move(0, 0, m.Offset, TextMode.Keep), InLine);
                if (real == null) continue;
                ap.Accept();
                engine.Replace(real);
                n++;
            }
            ap.Rebase();
            return n;
        }

        private static bool LineMatches(DimModel real, DimModel want) => Math.Abs((real.LinePt - want.LinePt).Dot(want.Outward)) < 0.1 * want.TextHeight;

        /// <summary>實際結果是否與預測相符: 標註線到位, 文字偏差不超過一個字高。</summary>
        internal static bool Matches(DimModel real, DimModel want) =>
            LineMatches(real, want)
            && (!real.HasText || (real.Text.C - want.Text.C).Length < want.TextHeight);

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
