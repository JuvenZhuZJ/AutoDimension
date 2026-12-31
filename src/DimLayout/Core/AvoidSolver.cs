using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>
    /// 把移動真正寫入圖面的介面。Apply 後必須緊跟 Accept 或 Reject。
    /// 返回 AutoCAD 重新生成後的實際幾何; 返回 null 表示失敗且已自行還原。
    /// </summary>
    public interface IMoveApplier
    {
        DimModel Apply(DimModel original, Move move);
        void Accept();
        void Reject();
        /// <summary>以目前狀態作為之後 Apply 的原始位置。</summary>
        void Rebase();
    }

    public sealed class AvoidResult
    {
        public int Before, After, Iterations;
        public Dictionary<Strategy, int> Used = new Dictionary<Strategy, int>();
        public HashSet<int> Moved = new HashSet<int>();
        public List<Conflict> Remaining = new List<Conflict>();
        /// <summary>預測可行但 AutoCAD 實際結果不合格而還原的次數。</summary>
        public int Rejected;
        /// <summary>避讓之前按組排開的標註數。</summary>
        public int Rows;
    }

    /// <summary>
    /// 貪心避讓。先只接受能完全消除重疊的位置; 都找不到時, 再接受能減少重疊的位置(密集處常需要逐步讓開)。
    /// 每接受一次移動, 該標註的重疊集合必然是原集合的真子集, 所以總重疊數嚴格遞減, 必定收斂。
    /// </summary>
    public sealed class AvoidSolver
    {
        /// <summary>完整避讓: 先把有問題的整組標註外移並排好, 剩下的個別重疊再逐個處理。</summary>
        public static AvoidResult RunAll(OverlapEngine engine, LayoutSettings set, IMoveApplier ap, Action checkCancel = null)
        {
            int before = engine.DetectAll(checkCancel).Count;
            int rows = ArrangePlanner.Execute(ArrangePlanner.Plan(engine.Scene.Dims.Where(d => d.Movable).ToList(), engine, set, checkCancel, onlyBad: true),
                                              engine, ap, checkCancel);
            AvoidResult r = new AvoidSolver(engine, set, ap, checkCancel).Run();
            r.Before = before; r.Rows = rows;
            return r;
        }

        private const int TriesPerStrategy = 3;
        private static readonly Strategy[] Order =
            { Strategy.Turn, Strategy.SlideText, Strategy.FlipSide, Strategy.OffsetLine, Strategy.Leader };

        private readonly OverlapEngine _engine;
        private readonly LayoutSettings _set;
        private readonly IMoveApplier _applier;
        private readonly Action _cancel;
        private readonly DimModel[] _orig;
        private readonly Move[] _cur;
        private bool _partial;      // 目前是否接受只減少一部分重疊的位置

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
                // 本輪待處理: 自己文字有重疊的優先, 重疊多的優先
                var todo = new List<(int dim, int own, int all)>();
                for (int k = 0; k < _orig.Length; k++)      // 偵測時可能讀入新的標註, 不能用 foreach
                {
                    DimModel d = _engine.Scene.Dims[k];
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
                // 完全消除已無進展時改為接受部分改善; 部分改善也沒有進展時, 繼續迭代結果不會變
                if (moved == 0 && _partial) break;
                _partial = moved == 0;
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
            HashSet<Conflict> cur = True(now);  // 其他標註可能已移開, 重新計算
            // 只有一處重疊時, 部分改善等同完全消除, 前面已經試過
            if (cur.Count == 0 || (_partial && cur.Count == 1)) return false;
            bool ownText = cur.Any(c => c.InvolvesTextOf(i));
            var near = new HashSet<Conflict>();
            _engine.Collect(now, _set.TextGap * now.Scale, near);

            foreach (Strategy st in Order)
            {
                // 移動文字只能解決自己文字的重疊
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
            return false; // 四種方法都不行: 保留現位置, 由呼叫者標記
        }

        /// <summary>
        /// 候選位置是否合格:
        /// 不出現任何原來沒有的重疊; 移動文字時自己文字的重疊必須全部消除; 外移標註線時必須全部消除。
        /// _partial 時放寬為: 剩餘重疊必須是原有重疊的真子集。
        /// checkGap 時還要求不新增"間隙不足"。
        /// </summary>
        private bool Ok(DimModel g, int i, Strategy st, HashSet<Conflict> cur, HashSet<Conflict> near, bool checkGap)
        {
            bool May(Conflict c) => cur.Contains(c) && (_partial || (st != Strategy.OffsetLine && !c.InvolvesTextOf(i)));
            var buf = new HashSet<Conflict>();
            if (!_engine.Collect(g, null, buf, May) || buf.Count >= cur.Count) return false;
            return !checkGap || _engine.Collect(g, _set.TextGap * g.Scale, buf,
                                                c => May(c) || (near.Contains(c) && !cur.Contains(c)));
        }

        /// <summary>按移動距離從小到大給出預測可行的位置(惰性求值)。</summary>
        private IEnumerable<Move> Feasible(int i, Strategy st, HashSet<Conflict> cur, HashSet<Conflict> near)
        {
            DimModel o = _orig[i];
            Move c0 = _cur[i];
            double max = _set.MaxMove * o.Scale, step = Math.Max(o.TextHeight * 0.25, max / 400);
            // 線性標註的文字必須留在自己的標註線旁; 引線也不能太長, 否則看不出歸屬
            double lo = Math.Min(o.P1.Dot(o.Dir), o.P2.Dot(o.Dir)), hi = Math.Max(o.P1.Dot(o.Dir), o.P2.Dot(o.Dir));
            double tw = o.Text.Radius(o.Dir), at = o.Text.C.Dot(o.Dir);
            bool Beside(Move m)
            {
                if (o.Kind != DimKind.Linear || !o.HasText || !m.MovesText || m.Mode == TextMode.Leader) return true;
                double c = at + m.Along;
                if (2 * tw <= hi - lo ? c - tw >= lo && c + tw <= hi : c >= lo && c <= hi) return true;
                return (c > hi && c - tw - hi <= 1.5 * o.TextHeight) || (c < lo && lo - c - tw <= 1.5 * o.TextHeight);
            }
            bool Good(Move m) => Beside(m) && m.Total <= max + 1e-9 && Ok(o.Simulate(m), i, st, cur, near, true);

            if (st == Strategy.SlideText || st == Strategy.OffsetLine)
            {
                if (st == Strategy.OffsetLine && o.Kind != DimKind.Linear && o.Kind != DimKind.Angular) yield break;
                Move Make(double t) => st == Strategy.SlideText
                    ? new Move(t, 0, c0.Offset, TextMode.Keep)
                    : new Move(c0.Along, c0.Across, c0.Offset + t, c0.Mode);
                // 座標標註只能向外延長引線; 標註線只能外移
                bool oneWay = st == Strategy.OffsetLine || o.Kind == DimKind.Ordinate;
                for (double t = step; t <= max + step * 0.5; t += step)
                {
                    foreach (double sign in oneWay ? new[] { 1.0 } : new[] { 1.0, -1.0 })
                    {
                        if (!Good(Make(sign * t))) continue;
                        // 在"上一步不行"和"這一步可行"之間二分, 逼近最小移動距離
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
            if (st == Strategy.Turn)
            {
                // 直徑標註繞圓心轉到空處, 文字仍在自己的引線上。從小角度開始試
                if (o.Kind != DimKind.Radial || o.Radius < 1e-9) yield break;
                for (int k = 1; k <= 36; k++)
                    foreach (int sign in k < 36 ? new[] { 1, -1 } : new[] { 1 })
                    {
                        var m = new Move(0, 0, 0, TextMode.Keep, sign * k * Math.PI / 36);
                        if (o.TextShift(m).Length <= max && Ok(o.Simulate(m), i, st, cur, near, true)) yield return m;
                    }
                yield break;
            }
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
                // 線性標註不用引線把文字拉走, 避不開時留在標註線旁並由呼叫者標記
                if (o.Kind == DimKind.Linear) yield break;
                // 引線: 在文字四周的網格上找空位
                double sx = Math.Max(o.TextHeight, max / 40), sy = Math.Max(o.TextHeight * 0.5, max / 40);
                // 座標標註本身就有引線, 不改 DIMTMOVE
                TextMode mode = o.Kind == DimKind.Ordinate ? TextMode.Keep : TextMode.Leader;
                double reach = Math.Min(max, 6 * o.TextHeight);
                for (double y = 0; y <= reach; y += sy)
                    for (double x = 0; x * x + y * y <= reach * reach; x += sx)
                    {
                        if (y < o.TextHeight && o.Kind != DimKind.Ordinate) continue; // 離標註線太近, 引線無意義
                        list.Add(new Move(x, y, c0.Offset, mode)); list.Add(new Move(x, -y, c0.Offset, mode));
                        if (x > 0) { list.Add(new Move(-x, y, c0.Offset, mode)); list.Add(new Move(-x, -y, c0.Offset, mode)); }
                    }
            }
            foreach (Move m in list.OrderBy(m => m.Total))
                if (Good(m)) yield return m;
        }

        /// <summary>翻到標註線另一側所需的垂直位移。文字壓線上上時, 兩側都可以。</summary>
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
