using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>一個標註的測量點(目前位置)。</summary>
    public sealed class FollowDim
    {
        public readonly int Index; public readonly V2[] Points;
        public FollowDim(int index, params V2[] points) { Index = index; Points = points; }
    }

    /// <summary>圖形: 端點、圓心等特徵點和線段。Offsets 為移動過的圖形從各個舊位置到目前位置的位移。</summary>
    public sealed class FollowPart
    {
        public List<V2> Marks = new List<V2>(); public List<Seg> Segs = new List<Seg>(); public List<V2> Offsets = new List<V2>();
        public Box? Bounds
        {
            get
            {
                Box? b = null;
                foreach (V2 p in Marks) { var x = new Box(p.X, p.Y, p.X, p.Y); b = b?.Union(x) ?? x; }
                foreach (Seg s in Segs) b = b?.Union(s.Box) ?? s.Box;
                return b;
            }
        }
    }

    public enum FollowState { Moved, InPlace, Unclear, NotFound }

    public sealed class FollowResult
    {
        public FollowState State = FollowState.NotFound;
        public List<(int dim, V2 offset)> Moves = new List<(int, V2)>();
        /// <summary>一端在移動過的圖形上, 另一端在沒有移動的圖形上: 跟著走會改變所量的位置, 所以不動。</summary>
        public int Between;
    }

    /// <summary>
    /// 圖形移動後, 找出屬於它而留在原處的標註, 以及應移動的距離。
    /// 依據是測量點: 把標註平移某個位移後, 測量點重新落在圖形的特徵點上, 說明它原本就標在這裡。
    /// </summary>
    public static class FollowPlanner
    {
        /// <summary>查詢某點是否落在圖形上: 2=特徵點, 1=線上, 0=不在。</summary>
        private sealed class Snap
        {
            private readonly SpatialGrid _g; private readonly double _tol;
            private readonly List<GridItem> _buf = new List<GridItem>();
            public Snap(IEnumerable<FollowPart> parts, double tol)
            {
                _tol = tol; _g = new SpatialGrid(tol * 300);
                foreach (FollowPart p in parts)
                {
                    foreach (V2 m in p.Marks) _g.AddSegment(1, new Seg(m, m), LineKind.Tail, false);
                    foreach (Seg s in p.Segs) _g.AddSegment(0, s, LineKind.Tail, false);
                }
            }
            public int Rank(V2 p)
            {
                _g.Query(new Box(p.X, p.Y, p.X, p.Y).Inflate(_tol), _buf);
                int r = 0;
                foreach (GridItem it in _buf)
                {
                    if (it.Owner == 1) { if ((it.Seg.A - p).Length <= _tol) return 2; }
                    else if (r == 0 && Distance(it.Seg, p) <= _tol) r = 1;
                }
                return r;
            }
            /// <summary>全部測量點都在圖形上時返回得分, 否則為 0。</summary>
            public int Score(FollowDim d, V2 off)
            {
                int sum = 0;
                foreach (V2 p in d.Points) { int r = Rank(p + off); if (r == 0) return 0; sum += r; }
                return sum;
            }
        }

        private static double Distance(Seg s, V2 p)
        {
            V2 v = s.B - s.A; double l = v.Dot(v);
            double t = l < 1e-24 ? 0 : Math.Max(0, Math.Min(1, (p - s.A).Dot(v) / l));
            return (s.A + v * t - p).Length;
        }

        // ---------------- 已知移動了多少 ----------------
        /// <summary>位移相同的圖形。</summary>
        private sealed class Group
        {
            public V2 Off; public List<FollowPart> Parts = new List<FollowPart>(); public Snap At;
            /// <summary>能確定留在舊位置的標註數, 和已經在目前位置的標註數。</summary>
            public int Sure, InPlace;
        }

        /// <param name="moved">移動過的圖形, 位於目前位置, 帶有各個舊位置的位移。</param>
        /// <param name="still">附近沒有移動的圖形。</param>
        /// <param name="tol">測量點與圖形的允許誤差。</param>
        public static FollowResult Known(IReadOnlyList<FollowDim> dims, IReadOnlyList<FollowPart> moved, IEnumerable<FollowPart> still, double tol)
        {
            var res = new FollowResult();
            var groups = new List<Group>();
            foreach (FollowPart part in moved)
                foreach (V2 off in part.Offsets)
                {
                    if (off.Length <= 2 * tol) continue;
                    Group g = groups.FirstOrDefault(x => (x.Off - off).Length <= tol);
                    if (g == null) groups.Add(g = new Group { Off = off });
                    if (!g.Parts.Contains(part)) g.Parts.Add(part);
                }
            if (groups.Count == 0) return res;
            foreach (Group g in groups) g.At = new Snap(g.Parts, tol);
            Snap here = new Snap(moved, tol), others = new Snap(still, tol);

            var ties = new List<(FollowDim d, List<Group> at)>(); var rest = new List<FollowDim>();
            foreach (FollowDim d in dims)
            {
                if (d.Points.Length == 0) continue;
                int now = 0, best = 0; var at = new List<Group>();
                int[] ranks = d.Points.Select(p => Math.Max(here.Rank(p), others.Rank(p))).ToArray();
                if (ranks.All(r => r > 0)) now = ranks.Sum();
                foreach (Group g in groups)
                {
                    int s = g.At.Score(d, g.Off);
                    if (s > best) { best = s; at.Clear(); }
                    if (s == best && s > 0) at.Add(g);
                }
                if (best > now && at.Count == 1) { at[0].Sure++; res.Moves.Add((d.Index, at[0].Off)); }
                else if (best > 0 && best >= now) ties.Add((d, at));
                else
                {
                    foreach (Group g in groups) if (g.At.Score(d, default) > 0) g.InPlace++;
                    rest.Add(d);
                }
            }

            // 舊位置和目前位置都說得通(例如孔距恰好等於移動距離): 跟隨同一圖形上其他能確定的標註
            foreach (var (d, at) in ties)
            {
                Group g = at.OrderByDescending(x => x.Sure).First();
                if (g.Sure > g.InPlace) res.Moves.Add((d.Index, g.Off));
            }
            // 個別測量點沒有落在任何圖形上(標在中心線交點、隨手點取等), 但位於某個移動過的圖形的舊範圍內:
            // 其他標註多數已確定時一起移動
            foreach (Group g in groups.OrderByDescending(x => x.Sure))
            {
                if (g.Sure <= g.InPlace) continue;
                List<Box> old = g.Parts.Select(p => p.Bounds).Where(b => b != null).Select(b => b.Value.Inflate(tol)).ToList();
                List<FollowDim> loose = rest.Where(d =>
                    d.Points.All(p => g.At.Rank(p + g.Off) > 0 || (others.Rank(p) == 0 && here.Rank(p) < 2))
                    && old.Any(b => d.Points.All(p => b.Contains(new Box(p.X + g.Off.X, p.Y + g.Off.Y, p.X + g.Off.X, p.Y + g.Off.Y))))).ToList();
                if (loose.Count > g.Sure) continue;
                foreach (FollowDim d in loose) { res.Moves.Add((d.Index, g.Off)); rest.Remove(d); }
            }
            res.Between = rest.Count(d => groups.Any(g =>
                d.Points.Any(p => g.At.Rank(p + g.Off) == 2 && others.Rank(p) == 0 && here.Rank(p) < 2)
                && d.Points.Any(p => g.At.Rank(p + g.Off) == 0 && others.Rank(p) > 0)));
            res.State = res.Moves.Count > 0 ? FollowState.Moved : FollowState.InPlace;
            return res;
        }

        // ---------------- 不知道移動了多少: 由選中的標註推算 ----------------
        /// <summary>
        /// dims 為同一個細部的標註。找一個位移, 使絕大多數標註的測量點重新落在圖形上;
        /// 找不到, 或有幾個位移同樣說得通時, 不移動。
        /// </summary>
        /// <param name="reach">最大位移。</param>
        public static FollowResult Infer(IReadOnlyList<FollowDim> dims, IReadOnlyList<FollowPart> parts, double tol, double reach)
        {
            var res = new FollowResult();
            List<FollowDim> use = dims.Where(d => d.Points.Length > 0).ToList();
            if (use.Count == 0) return res;
            var snap = new Snap(parts, tol);
            int Total(V2 o, out int full) { int sum = 0; full = 0; foreach (FollowDim d in use) { int s = snap.Score(d, o); if (s > 0) full++; sum += s; } return sum; }
            int now = Total(default, out int fullNow), most = 2 * use.Sum(d => d.Points.Length);
            if (now >= 0.95 * most) { res.State = FollowState.InPlace; return res; }

            // 每個測量點與附近每個特徵點的差都是一個可能的位移; 真正的位移會重複出現很多次
            List<V2> pts = Distinct(use.SelectMany(d => d.Points), tol), marks = Distinct(parts.SelectMany(p => p.Marks), tol);
            if (pts.Count > 150) pts = Enumerable.Range(0, 150).Select(i => pts[(int)((long)i * pts.Count / 150)]).ToList();
            var votes = new Dictionary<(long, long), (int n, V2 o)>(); double q = 4 * tol;
            foreach (V2 p in pts)
                foreach (V2 m in marks)
                {
                    V2 o = m - p;
                    if (Math.Abs(o.X) > reach || Math.Abs(o.Y) > reach || o.Length <= 2 * tol) continue;
                    var k = ((long)Math.Floor(o.X / q), (long)Math.Floor(o.Y / q));
                    votes[k] = votes.TryGetValue(k, out var v) ? (v.n + 1, v.o) : (1, o);
                }
            var found = new List<(int score, int full, V2 o)>();
            foreach (var v in votes.Values.OrderByDescending(v => v.n).ThenBy(v => v.o.Length).Take(60))
            {
                int s = Total(v.o, out int full);
                if (!found.Any(f => (f.o - v.o).Length <= q)) found.Add((s, full, v.o));
            }
            if (found.Count == 0) return res;
            var best = found.OrderByDescending(f => f.score).ThenBy(f => f.o.Length).First();
            if (best.full < 0.7 * use.Count || best.score < 0.6 * most) { res.State = fullNow >= 0.7 * use.Count ? FollowState.InPlace : FollowState.NotFound; return res; }
            if (now >= 0.9 * best.score || found.Any(f => (f.o - best.o).Length > q && f.score >= 0.9 * best.score)) { res.State = FollowState.Unclear; return res; }

            foreach (FollowDim d in use)
            {
                int there = snap.Score(d, best.o);
                if (snap.Score(d, default) > there) continue;       // 已經跟上
                // 一端屬於這個細部, 另一端量在別處而且目前仍對得上
                if (there == 0 && d.Points.Any(p => snap.Rank(p + best.o) == 2) && d.Points.Any(p => snap.Rank(p + best.o) == 0 && snap.Rank(p) == 2)) { res.Between++; continue; }
                res.Moves.Add((d.Index, best.o));
            }
            res.State = res.Moves.Count > 0 ? FollowState.Moved : FollowState.InPlace;
            return res;
        }

        private static List<V2> Distinct(IEnumerable<V2> pts, double tol) =>
            pts.GroupBy(p => (Math.Round(p.X / tol), Math.Round(p.Y / tol))).Select(g => g.First()).ToList();
    }

    /// <summary>圖形在某一時刻的位置: 若干代表點。只比較平移。</summary>
    public sealed class Pose
    {
        private readonly V2[] _p; private readonly object _kind;
        /// <param name="kind">例如圖塊定義; 不同時視為換了形狀。</param>
        public Pose(object kind, params V2[] points) { _kind = kind; _p = points; }

        /// <summary>從 this 到 now 若只是平移, 返回位移; 旋轉、縮放、拉伸等返回 null。</summary>
        public V2? To(Pose now)
        {
            if (!Equals(_kind, now._kind) || _p.Length != now._p.Length || _p.Length == 0) return null;
            V2 o = now._p[0] - _p[0];
            double eps = 1e-6 * (1 + _p.Concat(now._p).Max(p => Math.Abs(p.X) + Math.Abs(p.Y)) * 1e-3);
            for (int i = 1; i < _p.Length; i++) if ((now._p[i] - _p[i] - o).Length > eps) return null;
            return o.Length <= eps ? default(V2) : o;
        }
    }
}
