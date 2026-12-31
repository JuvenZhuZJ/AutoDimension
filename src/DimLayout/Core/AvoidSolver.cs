using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>
    /// 把移动真正写入图纸的接口。Apply 后必须紧跟 Accept 或 Reject。
    /// 返回 AutoCAD 重新生成后的实际几何; 返回 null 表示失败且已自行还原。
    /// </summary>
    public interface IMoveApplier
    {
        DimModel Apply(DimModel original, Move move);
        void Accept();
        void Reject();
    }

    public sealed class AvoidResult
    {
        public int Before, After, Iterations;
        public Dictionary<Strategy, int> Used = new Dictionary<Strategy, int>();
        public HashSet<int> Moved = new HashSet<int>();
        public List<Conflict> Remaining = new List<Conflict>();
        /// <summary>预测可行但 AutoCAD 实际结果不合格而还原的次数。</summary>
        public int Rejected;
    }

    /// <summary>
    /// 贪心避让。每接受一次移动, 该标注的重叠集合必然是原集合的真子集, 所以总重叠数严格递减, 必定收敛。
    /// </summary>
    public sealed class AvoidSolver
    {
        private const int TriesPerStrategy = 3;
        private static readonly Strategy[] Order =
            { Strategy.SlideText, Strategy.FlipSide, Strategy.OffsetLine, Strategy.Leader };

        private readonly OverlapEngine _engine;
        private readonly LayoutSettings _set;
        private readonly IMoveApplier _applier;
        private readonly Action _cancel;
        private readonly DimModel[] _orig;
        private readonly Move[] _cur;

        public AvoidSolver(OverlapEngine engine, LayoutSettings settings, IMoveApplier applier, Action checkCancel = null)
        {
            _engine = engine; _set = settings; _applier = applier; _cancel = checkCancel ?? (() => { });
            _orig = engine.Scene.Dims.ToArray();
            _cur = new Move[_orig.Length];
        }

        public AvoidResult Run()
        {
            var res = new AvoidResult { Before = _engine.DetectAll(_cancel).Count };
            for (int iter = 0; iter < _set.MaxIterations; iter++)
            {
                // 本轮待处理: 自己文字有重叠的优先, 重叠多的优先
                var todo = new List<(int dim, int own, int all)>();
                foreach (DimModel d in _engine.Scene.Dims)
                {
                    if (!d.Movable) continue;
                    HashSet<Conflict> t = True(d);
                    if (t.Count > 0) todo.Add((d.Index, t.Count(c => c.InvolvesTextOf(d.Index)), t.Count));
                }
                if (todo.Count == 0) break;
                res.Iterations++;
                int moved = 0;
                foreach (var it in todo.OrderByDescending(x => x.own).ThenByDescending(x => x.all).ThenBy(x => x.dim))
                {
                    _cancel();
                    if (TrySolve(it.dim, res)) moved++;
                }
                if (moved == 0) break; // 没有任何进展, 继续迭代结果也不会变
            }
            res.Remaining = _engine.DetectAll(_cancel);
            res.After = res.Remaining.Count;
            return res;
        }

        private HashSet<Conflict> True(DimModel d)
        {
            var t = new HashSet<Conflict>();
            _engine.Collect(d, null, t);
            return t;
        }

        private bool TrySolve(int i, AvoidResult res)
        {
            DimModel now = _engine.Scene.Dims[i];
            HashSet<Conflict> cur = True(now);  // 其他标注可能已移开, 重新计算
            if (cur.Count == 0) return false;
            bool ownText = cur.Any(c => c.InvolvesTextOf(i));
            var near = new HashSet<Conflict>();
            _engine.Collect(now, _set.TextGap * now.Scale, near);

            foreach (Strategy st in Order)
            {
                // 移动文字只能解决自己文字的重叠
                if (st != Strategy.OffsetLine && !ownText) continue;
                int tries = 0;
                foreach (Move m in Feasible(i, st, cur, near))
                {
                    _cancel();
                    DimModel real = _applier.Apply(_orig[i], m);
                    if (real != null && Ok(real, i, st, cur, near, checkGap: false))
                    {
                        _applier.Accept();
                        _engine.Replace(real);
                        _cur[i] = m;
                        res.Moved.Add(i);
                        res.Used.TryGetValue(st, out int n);
                        res.Used[st] = n + 1;
                        return true;
                    }
                    if (real != null) _applier.Reject();
                    res.Rejected++;
                    if (++tries >= TriesPerStrategy) break;
                }
            }
            return false; // 四种方法都不行: 保留现位置, 由调用者标记
        }

        /// <summary>
        /// 候选位置是否合格:
        /// 不出现任何原来没有的重叠; 移动文字时自己文字的重叠必须全部消除; 外移标注线时必须全部消除。
        /// checkGap 时还要求不新增"间隙不足"。
        /// </summary>
        private bool Ok(DimModel g, int i, Strategy st, HashSet<Conflict> cur, HashSet<Conflict> near, bool checkGap)
        {
            bool May(Conflict c) => st != Strategy.OffsetLine && !c.InvolvesTextOf(i) && cur.Contains(c);
            var buf = new HashSet<Conflict>();
            if (!_engine.Collect(g, null, buf, May)) return false;
            return !checkGap || _engine.Collect(g, _set.TextGap * g.Scale, buf,
                                                c => May(c) || (near.Contains(c) && !cur.Contains(c)));
        }

        /// <summary>按移动距离从小到大给出预测可行的位置(惰性求值)。</summary>
        private IEnumerable<Move> Feasible(int i, Strategy st, HashSet<Conflict> cur, HashSet<Conflict> near)
        {
            DimModel o = _orig[i];
            Move c0 = _cur[i];
            double max = _set.MaxMove * o.Scale, step = Math.Max(o.TextHeight * 0.25, max / 400);
            bool Good(Move m) => m.Total <= max + 1e-9 && Ok(o.Simulate(m), i, st, cur, near, true);

            if (st == Strategy.SlideText || st == Strategy.OffsetLine)
            {
                if (st == Strategy.OffsetLine && o.Kind != DimKind.Linear && o.Kind != DimKind.Angular) yield break;
                Move Make(double t) => st == Strategy.SlideText
                    ? new Move(t, 0, c0.Offset, TextMode.Keep)
                    : new Move(c0.Along, c0.Across, c0.Offset + t, c0.Mode);
                // 坐标标注只能向外延长引线; 标注线只能外移
                bool oneWay = st == Strategy.OffsetLine || o.Kind == DimKind.Ordinate;
                for (double t = step; t <= max + step * 0.5; t += step)
                {
                    foreach (double sign in oneWay ? new[] { 1.0 } : new[] { 1.0, -1.0 })
                    {
                        if (!Good(Make(sign * t))) continue;
                        // 在"上一步不行"和"这一步可行"之间二分, 逼近最小移动距离
                        double bad = t - step, good = t;
                        for (int k = 0; k < 4; k++)
                        {
                            double mid = (bad + good) / 2;
                            if (Good(Make(sign * mid))) good = mid; else bad = mid;
                        }
                        yield return Make(sign * good);
                    }
                }
                yield break;
            }

            var list = new List<Move>();
            if (st == Strategy.FlipSide)
            {
                if (o.Kind == DimKind.Ordinate || o.Kind == DimKind.Other) yield break;
                foreach (double across in FlipDistances(o))
                    for (double t = 0; t <= max; t += step)
                    {
                        list.Add(new Move(t, across, c0.Offset, TextMode.Free));
                        if (t > 0) list.Add(new Move(-t, across, c0.Offset, TextMode.Free));
                    }
            }
            else
            {
                // 引线: 在文字四周的网格上找空位
                double sx = Math.Max(o.TextHeight, max / 40), sy = Math.Max(o.TextHeight * 0.5, max / 40);
                // 坐标标注本身就有引线, 不改 DIMTMOVE
                TextMode mode = o.Kind == DimKind.Ordinate ? TextMode.Keep : TextMode.Leader;
                for (double y = 0; y <= max; y += sy)
                    for (double x = 0; x * x + y * y <= max * max; x += sx)
                    {
                        if (y < o.TextHeight && o.Kind != DimKind.Ordinate) continue; // 离标注线太近, 引线无意义
                        list.Add(new Move(x, y, c0.Offset, mode)); list.Add(new Move(x, -y, c0.Offset, mode));
                        if (x > 0) { list.Add(new Move(-x, y, c0.Offset, mode)); list.Add(new Move(-x, -y, c0.Offset, mode)); }
                    }
            }
            foreach (Move m in list.OrderBy(m => m.Total))
                if (Good(m)) yield return m;
        }

        /// <summary>翻到标注线另一侧所需的垂直位移。文字压在线上时, 两侧都可以。</summary>
        private IEnumerable<double> FlipDistances(DimModel o)
        {
            double rad, side;
            if (o.Kind == DimKind.Angular)
            {
                V2 r = (o.Text.C - o.Center).Unit;
                rad = o.Text.Radius(r); side = (o.Text.C - o.Center).Length - o.Radius;
            }
            else
            {
                rad = o.Text.Radius(o.Dir.Perp); side = (o.Text.C - o.LinePt).Dot(o.Dir.Perp);
            }
            double clear = rad + Math.Max(_set.TextGap * o.Scale, 0.1 * o.TextHeight);
            if (Math.Abs(side) < rad * 0.8) { yield return clear - side; yield return -clear - side; }
            else yield return side > 0 ? -side - clear : -side + clear;
        }
    }
}
