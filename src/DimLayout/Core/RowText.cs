using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>
    /// 為同一排標註安排文字。文字只能放在自己的標註線旁邊:
    /// 兩箭頭之間(慣用的一側, 其次是另一側), 或緊靠箭頭外側。絕不沿線滑到遠處, 否則看不出屬於哪個標註。
    /// </summary>
    public static class RowText
    {
        /// <summary>一個標註在本組座標系(沿線 u, 向外 n)中的尺寸。</summary>
        public sealed class Item
        {
            public DimModel Dim; public double Lo, Hi, W, R, Along, Side, Home, Stub, H;
            public double Mid => (Lo + Hi) / 2;
            public bool HasText => Dim.HasText;
        }

        /// <summary>文字的目標位置: 沿線座標, 以及相對標註線的向外距離。</summary>
        public readonly struct Slot
        {
            public readonly double Along, Side; public Slot(double a, double s) { Along = a; Side = s; }
        }

        private sealed class State
        {
            public double Cost; public State Prev; public Item Item; public Slot? Slot;
        }

        public static Item Measure(DimModel d, V2 u, V2 n)
        {
            var (lo, hi) = ArrangePlanner.Span(d, u);
            var it = new Item { Dim = d, Lo = lo, Hi = hi, H = d.TextHeight };
            double line = d.LinePt.Dot(n);
            foreach (DimSeg s in d.Lines)       // 尺寸界線超出標註線的長度
                if (s.Kind == LineKind.ExtLine) it.Stub = Math.Max(it.Stub, Math.Max(s.Seg.A.Dot(n), s.Seg.B.Dot(n)) - line);
            it.Stub = Math.Min(it.Stub, it.H);
            if (!d.HasText) return it;
            it.W = d.Text.Radius(u); it.R = d.Text.Radius(n);
            it.Along = d.Text.C.Dot(u); it.Side = d.Text.C.Dot(n) - line;
            it.Home = HomeSide(it, n);
            return it;
        }

        /// <summary>文字中心到標註線的慣用距離(向外為正)。目前位置已經合適(間隙與樣式相差不大)時保留, 避免無謂的微小移動。</summary>
        private static double HomeSide(Item it, V2 n)
        {
            DimModel d = it.Dim;
            bool beside = Math.Abs(it.Side) <= it.R + it.H;
            double sign;
            switch (d.TextPlace)
            {
                case TextPlace.Centered: return 0;
                case TextPlace.Above: sign = Math.Sign(d.Text.V.Dot(n)); break;
                case TextPlace.Below: sign = -Math.Sign(d.Text.V.Dot(n)); break;
                case TextPlace.Outside: sign = 1; break;
                default:
                    if (beside && Math.Abs(it.Side) < 0.5 * it.R) return 0;
                    sign = Math.Sign(it.Side); break;
            }
            if (sign == 0) sign = 1;
            double usual = it.R + (d.TextOffset > 0 ? d.TextOffset : 0.25 * it.H);
            return it.Side * sign >= it.R * 0.9 && it.Side * sign <= usual + 0.25 * it.H ? it.Side : sign * usual;
        }

        /// <summary>文字是否已經離開自己的標註線, 看不出歸屬。</summary>
        public static bool Strayed(Item it) => it.HasText &&
            (Math.Abs(it.Side) > it.R + 1.5 * it.H || it.Along - it.W > it.Hi + 2 * it.H || it.Along + it.W < it.Lo - 2 * it.H);

        /// <summary>文字在標註線的非慣用側, 但寬度足以放回兩條尺寸界線之間。</summary>
        public static bool Flipped(Item it) => it.HasText && it.Side * it.Home < 0 && 2 * it.W + 0.2 * it.H <= it.Hi - it.Lo;

        /// <summary>
        /// 安排一排文字。outer: 更外各排標註(其尺寸界線會穿過本排)。返回放不下的標註, 由呼叫者移到新的一排。
        /// </summary>
        public static List<Item> Place(List<Item> row, IReadOnlyList<Item> outer, double textGap, Dictionary<Item, Slot> result)
        {
            List<Item> sorted = row.Where(i => i.HasText).OrderBy(i => i.Mid).ThenBy(i => i.Hi).ToList();
            double[] cross = outer.SelectMany(i => new[] { i.Lo, i.Hi }).Distinct().OrderBy(x => x).ToArray();
            double[] inner = row.SelectMany(i => new[] { i.Lo, i.Hi }).Concat(cross).Distinct().OrderBy(x => x).ToArray();

            var beam = new List<State> { new State() };
            foreach (Item it in sorted)
            {
                var next = new List<State>();
                foreach (State st in beam)
                {
                    foreach (var (slot, cost) in Options(it, row, st, inner, cross, textGap))
                        next.Add(new State { Prev = st, Item = it, Slot = slot, Cost = st.Cost + cost });
                    next.Add(new State { Prev = st, Item = it, Slot = null, Cost = st.Cost + 100 });
                }
                beam = next.OrderBy(s => s.Cost).Take(40).ToList();
            }
            var failed = new List<Item>();
            for (State s = beam[0]; s.Item != null; s = s.Prev)
                if (s.Slot.HasValue) result[s.Item] = s.Slot.Value; else failed.Add(s.Item);
            return failed;
        }

        private static IEnumerable<(Slot, double)> Options(Item it, List<Item> row, State st, double[] inner, double[] cross, double gap)
        {
            double line = 0.1 * it.H, away = 0.3 * it.H;
            bool tiny = it.Hi - it.Lo < 0.7 * 2 * it.W;
            // 很短的尺寸: 文字跨到相鄰標註上方容易誤讀, 不如放在箭頭外側
            double over = tiny && row.Any(o => o != it) ? 3 : 0;
            // 兩箭頭之間, 慣用側; 其次另一側。外側要讓開尺寸界線的超出部分
            foreach (bool flip in new[] { false, true })
            {
                double side = it.Home;
                if (flip)
                {
                    if (side == 0) break;
                    side = -Math.Sign(side) * (Math.Abs(side));
                    if (side > 0) side = Math.Max(side, it.R + it.Stub + line);
                }
                double[] walls = side > 0 && side - it.R >= it.Stub ? cross : inner;
                var c = Fit(it, it.Mid, it.Lo, it.Hi, side, walls, line, st, gap);
                if (c != null) yield return (new Slot(c.Value.at, side), c.Value.cost + over + (flip ? 2 : 0) + Math.Abs(c.Value.at - it.Mid) / it.H * 0.3);
            }
            // 緊靠箭頭外側, 只適合很短的尺寸; 其餘的換到標註線另一側更清楚。
            // 相鄰一側還有同排標註時容易誤讀, 代價也較高
            double pad = it.Home == 0 ? 2 * it.H : away;
            foreach (int dir in new[] { -1, 1 })
            {
                double c0 = dir < 0 ? it.Lo - it.W - pad : it.Hi + it.W + pad;
                double[] walls = it.Home > 0 && it.Home - it.R >= it.Stub ? cross : inner;
                var fit = Fit(it, c0, c0, c0, it.Home, walls, line, st, gap);
                if (fit == null) continue;
                bool taken = row.Any(o => o != it && (dir < 0 ? o.Lo < it.Lo - line && o.Hi > c0 - it.W : o.Hi > it.Hi + line && o.Lo < c0 + it.W));
                yield return (new Slot(c0, it.Home), fit.Value.cost + (taken ? 6 : 1.5) + (tiny ? 0 : 8));
            }
        }

        /// <summary>在 [min, max] 內找離 want 最近、不壓線也不碰已放文字的位置。</summary>
        private static (double at, double cost)? Fit(Item it, double want, double min, double max, double side, double[] walls, double wallGap, State st, double gap)
        {
            double? c = FitGap(it, want, min, max, side, walls, wallGap, st, gap);
            if (c != null) return (c.Value, 0);
            // 設定的間隙是理想值: 留不出來時寧可與同排文字靠近一些(仍不相碰), 也不換到另一側
            double tight = 0.15 * it.H;
            c = gap > tight ? FitGap(it, want, min, max, side, walls, wallGap, st, tight) : null;
            return c == null ? ((double, double)?)null : (c.Value, 0.5);
        }
        private static double? FitGap(Item it, double want, double min, double max, double side, double[] walls, double wallGap, State st, double gap)
        {
            var blocks = new List<(double lo, double hi)>();
            foreach (double w in walls)
                if (w > min - it.W - wallGap && w < max + it.W + wallGap) blocks.Add((w - it.W - wallGap, w + it.W + wallGap));
            for (State s = st; s.Item != null; s = s.Prev)
            {
                if (!s.Slot.HasValue) continue;
                Slot o = s.Slot.Value;
                if (Math.Abs(o.Side - side) >= it.R + s.Item.R) continue;   // 分別在標註線兩側
                double r = it.W + s.Item.W + gap;
                blocks.Add((o.Along - r, o.Along + r));
            }
            const double eps = 1e-9;
            double? best = null;
            foreach (double c in new[] { want }.Concat(blocks.Select(b => b.lo)).Concat(blocks.Select(b => b.hi)))
            {
                if (c < min - eps || c > max + eps || (best != null && Math.Abs(c - want) >= Math.Abs(best.Value - want))) continue;
                if (blocks.All(b => c <= b.lo + eps || c >= b.hi - eps)) best = c;
            }
            return best;
        }
    }
}
