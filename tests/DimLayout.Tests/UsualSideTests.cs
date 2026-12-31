using System;
using System.Linq;
using DimLayout.Core;
using Xunit;

namespace DimLayout.Tests
{
    /// <summary>
    /// 文字應留在標註線慣用的一側, 那一側沒有空間時才換側。尺寸為虛構, 以字高為單位。
    /// 板左側有一個很短的豎向標註, 文字在線的左邊、箭頭上方較遠處, 壓到板上方短標註的文字和標註線。
    /// </summary>
    public class UsualSideTests
    {
        private static V2 P(double x, double y) => new V2(x, y);

        private static DimModel Dim(Scene s, double a, double b, bool vertical, double line, double measured, double hw, double hh, double at)
        {
            V2 Q(double t, double v) => vertical ? P(v, t) : P(t, v);
            V2 dir = vertical ? P(0, 1) : P(1, 0), up = vertical ? P(-1, 0) : P(0, 1);
            double sign = Math.Sign(line - measured);
            var d = new DimModel
            {
                Index = s.Dims.Count, Label = "D" + s.Dims.Count, Kind = DimKind.Linear, Target = true, Movable = true, HasText = true, Scale = 0.4, TextHeight = 1,
                Dir = dir, P1 = Q(a, measured), P2 = Q(b, measured), LinePt = Q(b, line), TextPlace = TextPlace.Above, TextOffset = 0.4,
                Text = new Obb(Q(at, line) + up * (hh + 0.4), dir, hw, hh)
            };
            d.Lines.Add(new DimSeg(new Seg(Q(a, line), Q(b, line)), LineKind.DimLine));
            foreach (double t in new[] { a, b }) d.Lines.Add(new DimSeg(new Seg(Q(t, measured + sign * 0.25), Q(t, line + sign * 0.5)), LineKind.ExtLine));
            // 文字在箭頭外側時, 標註線延長到文字旁
            d.Lines.Add(new DimSeg(new Seg(Q(Math.Min(a - 2, at < a ? at - hw : a), line), Q(a, line)), LineKind.Tail));
            d.Lines.Add(new DimSeg(new Seg(Q(b, line), Q(Math.Max(b + 2, at > b ? at + hw : b), line)), LineKind.Tail));
            s.Dims.Add(d);
            return d;
        }
        private static Scene Corner(double span, double hw, double hh, double x, double up, double w, double y, double hw2, double at2)
        {
            var s = new Scene();
            T.Line(s, 0, 0, 20, 0); T.Line(s, 20, 0, 20, -12); T.Line(s, 20, -12, 0, -12); T.Line(s, 0, -12, 0, 0);
            Dim(s, -span, 0, true, x, 0, hw, hh, hw + up);
            Dim(s, 0, w, false, y, 0, hw2, 0.5, at2);
            return s;
        }

        /// <summary>箭頭外側的文字用 Keep 移動時, AutoCAD 的結果與預測不符。</summary>
        private sealed class NoKeep : FakeApplier
        {
            private readonly bool _fails;
            public NoKeep(bool fails) => _fails = fails;
            public override DimModel Apply(DimModel o, Move m)
            {
                DimModel g = base.Apply(o, m);
                double c = g.Text.C.Dot(o.Dir), a = o.P1.Dot(o.Dir), b = o.P2.Dot(o.Dir);
                if (m.Mode != TextMode.Keep || !m.MovesText || (c >= Math.Min(a, b) && c <= Math.Max(a, b))) return g;
                return _fails ? null : o.Simulate(new Move(0, 0, m.Offset, TextMode.Keep));     // 失敗, 或文字留在原處
            }
        }
        private static IMoveApplier Cad(int k) => k == 0 ? new FakeApplier() : new NoKeep(k == 1);
        private static bool Left(DimModel d) => d.Text.C.X < d.LinePt.X;

        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)]
        public void ShortDimStaysOnUsualSide(int cad)
        {
            foreach (bool rows in new[] { true, false })
            {
                Scene s = Corner(0.6, 0.9, 1, -3, 2.6, 1.4, 3.4, 1.3, -3.2);
                var e = new OverlapEngine(s); var set = new LayoutSettings();
                Assert.Contains(e.DetectAll(), c => c.InvolvesTextOf(0));
                AvoidResult r = rows ? AvoidSolver.RunAll(e, set, Cad(cad)) : new AvoidSolver(e, set, Cad(cad)).Run();
                Assert.Equal(0, r.After);
                Assert.True(Left(s.Dims[0]));
                // 緊鄰自己的標註線和箭頭
                Assert.InRange(s.Dims[0].LinePt.X - s.Dims[0].Text.C.X - 1, 0, 1);
            }
        }

        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)]
        public void ManyLayouts_NeverSwitchWhenNothingBlocks(int cad)
        {
            var r = new Random(3); int n = 0;
            for (int i = 0; i < 1500; i++)
            {
                double U(double a, double b) => a + (b - a) * r.NextDouble();
                double hw2 = U(0.4, 1.6);
                Scene s = Corner(U(0.2, 1.5), U(0.4, 1.6), i % 2 == 0 ? 0.5 : 1, -U(1, 5), U(0.2, 5), U(0.3, 2), U(1, 5), hw2, -hw2 - U(0.2, 3));
                var e = new OverlapEngine(s);
                if (!e.DetectAll().Any(c => c.InvolvesTextOf(0))) continue;
                n++;
                AvoidResult a = AvoidSolver.RunAll(e, new LayoutSettings(), Cad(cad));
                Assert.Equal(0, a.After); Assert.True(Left(s.Dims[0]), "layout " + i);
            }
            Assert.True(n > 200);
        }

        [Fact]
        public void SwitchesOnlyWhenUsualSideIsFull()
        {
            // 左側整條被圖形佔滿
            Scene s = Corner(0.6, 0.9, 1, -3, 2.6, 1.4, 3.4, 1.3, -3.2);
            for (double x = -6; x < -3.4; x += 0.5) T.Line(s, x, -20, x, 20);
            Assert.Equal(0, AvoidSolver.RunAll(new OverlapEngine(s), new LayoutSettings(), new FakeApplier()).After);
            Assert.False(Left(s.Dims[0]));
        }

        [Fact]
        public void TextSwitchedByOlderVersionComesBack()
        {
            Scene s = Corner(0.6, 0.9, 1, -3, 0.4, 1.4, 6, 0.5, 0.7);
            DimModel d = s.Dims[0]; s.Dims[0] = d = d.Simulate(new Move(0, 2 * (d.LinePt - d.Text.C).Dot(d.Dir.Perp), 0, TextMode.Free));
            Assert.False(Left(d));
            var e = new OverlapEngine(s);
            Assert.Empty(e.DetectAll());
            Assert.Equal(0, AvoidSolver.RunAll(e, new LayoutSettings(), new FakeApplier()).After);
            Assert.True(Left(s.Dims[0]));
            Assert.Empty(AvoidSolver.RunAll(e, new LayoutSettings(), new FakeApplier()).Moved);     // 之後不再變動
        }
    }
}
