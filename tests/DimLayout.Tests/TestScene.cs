using System;
using System.Collections.Generic;
using DimLayout.Core;

namespace DimLayout.Tests
{
    /// <summary>用假想的標註幾何搭建測試場景。</summary>
    internal static class T
    {
        /// <summary>線性標註: 文字居中位於標註線外側, 與 AutoCAD 的 DIMTAD=1 類似。</summary>
        public static DimModel Dim(Scene s, V2 p1, V2 p2, double offset, double w = 10, double h = 3.5,
                                   double scale = 1, bool movable = true, bool target = true, V2? dir = null)
        {
            V2 u = (dir ?? (p2 - p1)).Unit, n = u.Perp;
            double baseV = Math.Max(p1.Dot(n), p2.Dot(n));
            double v = offset >= 0 ? baseV + offset : Math.Min(p1.Dot(n), p2.Dot(n)) + offset;
            V2 a = u * p1.Dot(u) + n * v, b = u * p2.Dot(u) + n * v;
            var d = new DimModel
            {
                Index = s.Dims.Count, Label = "D" + s.Dims.Count, Kind = DimKind.Linear, Movable = movable, Target = target,
                Scale = scale, TextHeight = h, HasText = true, Dir = u, P1 = p1, P2 = p2, LinePt = b,
                Text = new Obb((a + b) * 0.5 + n * (h * 0.5 + 0.6 * scale), u, w / 2, h / 2)
            };
            d.Lines.Add(new DimSeg(new Seg(a, b), LineKind.DimLine));
            V2 o = n * Math.Sign(offset);
            d.Lines.Add(new DimSeg(new Seg(p1 + o * scale, a + o * scale), LineKind.ExtLine));
            d.Lines.Add(new DimSeg(new Seg(p2 + o * scale, b + o * scale), LineKind.ExtLine));
            s.Dims.Add(d);
            return d;
        }
        public static void Line(Scene s, double x0, double y0, double x1, double y1)
        {
            var o = new Obstacle { Label = "L" + s.Obstacles.Count };
            o.Segs.Add(new Seg(new V2(x0, y0), new V2(x1, y1)));
            s.Obstacles.Add(o);
        }
        public static AvoidResult Solve(Scene s, LayoutSettings set = null, IMoveApplier ap = null) =>
            new AvoidSolver(new OverlapEngine(s), set ?? new LayoutSettings(), ap ?? new FakeApplier()).Run();

        public static void Shift(Scene s, IEnumerable<LineShift> shifts)
        {
            foreach (LineShift k in shifts)
            {
                DimModel d = s.Dims[k.Dim];
                s.Dims[k.Dim] = d.Simulate(new Move(0, 0, k.Delta.Dot(d.Outward), TextMode.Keep));
            }
        }
    }

    /// <summary>假想的 AutoCAD: 實際結果等於預測結果。</summary>
    internal class FakeApplier : IMoveApplier
    {
        public int Applied, Accepted, Rejected;
        public virtual DimModel Apply(DimModel o, Move m) { Applied++; return o.Simulate(m); }
        public void Accept() => Accepted++;
        public void Reject() => Rejected++;
        public void Rebase() { }
    }
}
