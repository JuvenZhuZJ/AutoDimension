using System;
using System.Collections.Generic;
using System.Linq;
using DimLayout.Core;
using Xunit;
using Xunit.Abstractions;

namespace DimLayout.Tests
{
    /// <summary>小板配大字的虛構案例(英制, 帶堆疊分數): 字高與板的尺寸相比很大, 按標註比例換算的距離不夠用。尺寸均為隨意設定。</summary>
    public class PlateTests
    {
        private readonly ITestOutputHelper _out;
        public PlateTests(ITestOutputHelper o) => _out = o;
        private const double H = 2;     // 字高(英寸)

        /// <summary>side: 標註所在側的外法向; at: 標註線到板邊的距離; chars: 文字寬度(字高的倍數)。</summary>
        private static void Dim(Scene s, double a, double b, bool vertical, double line, double measureAt, double chars, bool stacked, double scale)
        {
            V2 P(double t, double v) => vertical ? new V2(v, t) : new V2(t, v);
            V2 dir = vertical ? new V2(0, 1) : new V2(1, 0);
            V2 up = vertical ? new V2(-1, 0) : new V2(0, 1);  // 文字在標註線上方(豎向在左側)
            double hh = stacked ? H : H / 2, sgn = Math.Sign(line - measureAt);
            var d = new DimModel
            {
                Index = s.Dims.Count, Label = "D" + s.Dims.Count, Kind = DimKind.Linear, Target = true, Movable = true, HasText = true,
                Scale = scale, TextHeight = H, Dir = dir, P1 = P(a, measureAt), P2 = P(b, measureAt), LinePt = P(b, line),
                Text = new Obb(P((a + b) / 2, line) + up * (hh + 0.25 * H), dir, chars * H / 2, hh)
            };
            d.Lines.Add(new DimSeg(new Seg(P(a, line), P(b, line)), LineKind.DimLine));
            d.Lines.Add(new DimSeg(new Seg(P(a, measureAt + sgn * 0.2), P(a, line + sgn * 0.3)), LineKind.ExtLine));
            d.Lines.Add(new DimSeg(new Seg(P(b, measureAt + sgn * 0.2), P(b, line + sgn * 0.3)), LineKind.ExtLine));
            s.Dims.Add(d);
        }

        private static Scene Plate(double scale)
        {
            var s = new Scene();
            var o = new Obstacle { Label = "INSERT" };
            void L(double x0, double y0, double x1, double y1) => o.Segs.Add(new Seg(new V2(x0, y0), new V2(x1, y1)));
            void R(double x0, double y0, double x1, double y1) { L(x0, y0, x1, y0); L(x1, y0, x1, y1); L(x1, y1, x0, y1); L(x0, y1, x0, y0); }
            R(0, 0, 16, 9); R(6, 5, 9, 8);
            foreach (double x in new[] { 1.5, 5, 11, 14.5 }) foreach (double y in new[] { 1.5, 7.5 }) R(x - .25, y - .25, x + .25, y + .25);
            s.Obstacles.Add(o);
            // 下方: 一排帶分數的連續尺寸, 加總尺寸
            Dim(s, 0, 1.5, false, -1, 0, 1.2, false, scale); Dim(s, 1.5, 6.375, false, -1, 0, 2.6, true, scale);
            Dim(s, 6.375, 10.25, false, -1, 0, 2.6, true, scale); Dim(s, 10.25, 14.5, false, -1, 0, 2.6, true, scale);
            Dim(s, 14.5, 16, false, -1, 0, 1.2, false, scale); Dim(s, 0, 16, false, -4, 0, 3, false, scale);
            // 上方
            Dim(s, 1.5, 5, false, 10.5, 9, 1.2, false, scale); Dim(s, 5, 11, false, 10.5, 9, 1.2, false, scale);
            Dim(s, 11, 14.5, false, 10.5, 9, 1.2, false, scale); Dim(s, 14.5, 16, false, 10.5, 9, 1.2, false, scale);
            // 左側和右側
            Dim(s, 0, 1.5, true, -1.5, 0, 1.2, false, scale); Dim(s, 1.5, 7.5, true, -1.5, 0, 1.2, false, scale);
            Dim(s, 7.5, 9, true, -1.5, 0, 1.2, false, scale); Dim(s, 0, 9, true, -4, 0, 1.2, false, scale);
            Dim(s, 0, 4.625, true, 17.5, 16, 2.9, true, scale); Dim(s, 4.625, 9, true, 17.5, 16, 2.9, true, scale);
            Dim(s, 0, 9, true, 20, 16, 1.2, false, scale);
            return s;
        }

        private (int before, AvoidResult r, Scene s) Auto(double scale)
        {
            Scene s = Plate(scale); var set = new LayoutSettings();
            int before = new OverlapEngine(s).DetectAll().Count;
            var e = new OverlapEngine(s);
            ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims, e, set), e, new FakeApplier());
            T.Shift(s, AlignPlanner.SnapRows(s.Dims, set));
            int mid = new OverlapEngine(s).DetectAll().Count;
            AvoidResult r = T.Solve(s, set);
            _out.WriteLine($"scale {scale}: {before} -> arrange {mid} -> {r.After}; moved {r.Moved.Count} iter {r.Iterations} " + string.Join(",", r.Used.Select(k => k.Key + "=" + k.Value)));
            foreach (Conflict c in r.Remaining) _out.WriteLine($"  {c.Kind} {c.A} {c.B}");
            return (before, r, s);
        }

        /// <summary>比例與字高不相稱時, 單靠逐個避讓無法完全避開, 但部分改善仍應減少重疊。</summary>
        [Fact]
        public void TinyScale_CannotClearButImproves()
        {
            AvoidResult r = T.Solve(Plate(0.04));
            Assert.InRange(r.After, 1, r.Before - 5);
        }

        /// <summary>標註線緊貼板邊的小板。避讓和一鍵排版都應把整個標註外移, 而不是把文字滑到遠處。</summary>
        private static Scene Tight(double frac)
        {
            var s = new Scene(); const double g = 0.15, k = 0.8;
            var o = new Obstacle { Label = "INSERT" };
            V2[] c = { new V2(0, 0), new V2(16, 0), new V2(16, 9), new V2(0, 9) };
            for (int i = 0; i < 4; i++) o.Segs.Add(new Seg(c[i], c[(i + 1) % 4]));
            s.Obstacles.Add(o);
            double[] x = { 0, 1.5, 6.375, 10.25, 14.5, 16 };
            for (int i = 0; i < 5; i++) Dim(s, x[i], x[i + 1], false, -g, 0, i % 4 == 0 ? 1.2 : frac, i % 4 != 0, k);   // 0-4 下方
            Dim(s, 0, 1.5, false, 9 + g, 9, 1.2, false, k); Dim(s, 1.5, 14.5, false, 9 + g, 9, 1.2, false, k);         // 5-8 上方
            Dim(s, 14.5, 16, false, 9 + g, 9, 1.2, false, k); Dim(s, 0, 16, false, 9 + 2 * g, 9, 1.2, false, k);
            Dim(s, 0, 1.5, true, -g, 0, 1.2, false, k); Dim(s, 1.5, 7.5, true, -g, 0, 0.7, false, k);                   // 9-12 左側
            Dim(s, 7.5, 9, true, -g, 0, 1.2, false, k); Dim(s, 0, 9, true, -2 * g, 0, 0.7, false, k);
            Dim(s, 0, 4.625, true, 16 + g, 16, frac, true, k); Dim(s, 4.625, 9, true, 16 + g, 16, frac, true, k);       // 13-14 右側
            return s;
        }

        [Theory]
        [InlineData(1.95, false)] [InlineData(1.95, true)] [InlineData(2.6, false)] [InlineData(2.6, true)]
        public void TightPlate_WholeDimsMoveOutAndTextStaysBeside(double frac, bool auto)
        {
            Scene s = Tight(frac); var set = new LayoutSettings(); var e = new OverlapEngine(s);
            if (auto) ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims, e, set), e, new FakeApplier());
            AvoidResult r = AvoidSolver.RunAll(e, set, new FakeApplier());
            Assert.Equal(0, r.After);
            double Dist(DimModel d) => (d.LinePt - d.P1).Dot(d.Outward);
            foreach (DimModel d in s.Dims)
            {
                Assert.True(Dist(d) >= 2 * H, d.Label);                                             // 尺寸界線夠長
                double side = Math.Abs((d.Text.C - d.LinePt).Dot(d.Dir.Perp)) - d.Text.HH;
                Assert.InRange(side, 0, H);                                                         // 文字緊鄰自己的標註線
                double a = d.P1.Dot(d.Dir), b = d.P2.Dot(d.Dir), t = d.Text.C.Dot(d.Dir);
                if (b - a > 2) Assert.InRange(t, a, b);                                             // 只有很短的尺寸放在箭頭外側
                else Assert.InRange(Math.Max(a - t, t - b) - d.Text.HW, 0, H);
            }
            void Row(params int[] k) => Assert.All(k, i => Assert.Equal(Dist(s.Dims[k[0]]), Dist(s.Dims[i]), 6));
            Row(5, 6, 7); Row(9, 10, 11); Row(13, 14);
            if (frac < 2) Row(0, 1, 2, 3, 4);                                                       // 分數寬度接近間距時仍是一排
            Assert.Equal(Dist(s.Dims[8]) - Dist(s.Dims[5]), Dist(s.Dims[12]) - Dist(s.Dims[9]), 6); // 排距一致
            // 再執行一次不應改變
            Assert.Empty(ArrangePlanner.Plan(s.Dims, e, set, onlyBad: true).Moves);
        }

        /// <summary>豎向一排三個尺寸, 中間的文字剛好放得下(虛構尺寸): 都留在慣用的一側, 不因同排間隙不足而換側。</summary>
        [Fact]
        public void TextThatFitsStaysOnUsualSide()
        {
            foreach (double gap in new[] { 1, 1.5 }) foreach (double w in new[] { 4.5, 4.6, 4.7 })
            {
                var s = new Scene(); double k = 0.4 * H;
                Dim(s, 0, 4.8 * H, true, -0.2 * H, 0, 4.5, true, k); Dim(s, 4.8 * H, 9.8 * H, true, -0.2 * H, 0, w, true, k);
                Dim(s, 9.8 * H, 10.3 * H, true, -0.2 * H, 0, 1.2, false, k);
                foreach (DimModel d in s.Dims) for (int i = 1; i < 3; i++)      // 尺寸界線超出標註線半個字高
                    d.Lines[i] = new DimSeg(new Seg(d.Lines[i].Seg.A, d.Lines[i].Seg.B + new V2(0.3 - 0.5 * H, 0)), LineKind.ExtLine);
                AvoidResult r = AvoidSolver.RunAll(new OverlapEngine(s), new LayoutSettings { TextGap = gap }, new FakeApplier());
                Assert.Equal(0, r.After);
                Assert.All(s.Dims, d => Assert.True(d.Text.C.X < d.LinePt.X));
                DimModel m = s.Dims[1];
                Assert.InRange(m.Text.C.Y, 4.8 * H + m.Text.HW, 9.8 * H - m.Text.HW);
                Assert.True(m.Text.C.Y - m.Text.HW - s.Dims[0].Text.C.Y - s.Dims[0].Text.HW >= 0.15 * H - 1e-9);

                // 舊版已經把它換到另一側而且沒有重疊: 再執行避讓時應放回來, 之後不再變動
                m = m.Simulate(new Move(0, -2 * (m.Text.C - m.LinePt).Dot(m.Dir.Perp), 0, TextMode.Free));
                m.TextPlace = TextPlace.Above; s.Dims[1] = m;
                var e = new OverlapEngine(s); var set = new LayoutSettings { TextGap = gap };
                Assert.Empty(e.DetectAll());
                Assert.Equal(0, AvoidSolver.RunAll(e, set, new FakeApplier()).After);
                Assert.True(s.Dims[1].Text.C.X < s.Dims[1].LinePt.X);
                Assert.Empty(ArrangePlanner.Plan(s.Dims, e, set, onlyBad: true).Moves);
            }
        }

        /// <summary>換成較小文字後重新排距: 各排向圖形靠近, 不產生重疊, 文字仍在自己的標註線旁。</summary>
        [Theory]
        [InlineData(0.6)] [InlineData(0.4)]
        public void Respace_PullsRowsInForSmallerText(double k)
        {
            Scene s = Tight(1.95); var set = new LayoutSettings();
            AvoidSolver.RunAll(new OverlapEngine(s), set, new FakeApplier());
            double Dist(DimModel d) => (d.LinePt - d.P1).Dot(d.Outward);
            double[] was = s.Dims.Select(Dist).ToArray();
            for (int i = 0; i < s.Dims.Count; i++)      // 樣式變小, 標註線位置不變
            {
                DimModel d = s.Dims[i].Simulate(new Move(0, 0, 0, TextMode.Keep));
                V2 mid = d.LinePt + d.Dir * ((d.Text.C - d.LinePt).Dot(d.Dir));
                d.Text = new Obb(mid + (d.Text.C - mid) * k, d.Text.U, d.Text.HW * k, d.Text.HH * k);
                d.TextHeight *= k; d.Scale *= k; s.Dims[i] = d;
            }
            var e = new OverlapEngine(s);
            ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims.ToList(), e, set, noWorse: true), e, new FakeApplier());
            Assert.Equal(0, AvoidSolver.RunAll(e, set, new FakeApplier()).After);
            for (int i = 0; i < was.Length; i++)
            {
                Assert.InRange(Dist(s.Dims[i]), 2 * H * k, was[i] * (k + 0.15));
                Assert.InRange(Math.Abs((s.Dims[i].Text.C - s.Dims[i].LinePt).Dot(s.Dims[i].Dir.Perp)) - s.Dims[i].Text.HH, 0, H * k);
            }
            Assert.Empty(ArrangePlanner.Plan(s.Dims.ToList(), e, set, noWorse: true).Moves);
        }

        [Fact]
        public void Respace_LeavesUnselectedAlone()
        {
            // 只選下方和左側的標註: 切換樣式後的完整流程不能移動其他標註, 也不能增加重疊
            Scene s = Plate(1);
            foreach (DimModel d in s.Dims.Skip(6)) if (d.Index < 10 || d.Index > 13) d.Target = d.Movable = false;
            var fixedDims = s.Dims.Where(d => !d.Movable).Select(d => (d.Index, d.LinePt, d.Text.C)).ToList();
            Assert.NotEmpty(fixedDims);
            var e = new OverlapEngine(s); var set = new LayoutSettings(); var ap = new FakeApplier();
            int before = e.DetectAll().Count;
            ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims.Where(d => d.Movable).ToList(), e, set, noWorse: true), e, ap);
            AvoidResult r = AvoidSolver.RunAll(e, set, ap);
            Assert.True(r.After < before);
            Assert.All(fixedDims, f => { Assert.Equal(f.LinePt, s.Dims[f.Index].LinePt); Assert.Equal(f.C, s.Dims[f.Index].Text.C); });
        }

        [Fact]
        public void Respace_NeverAddsOverlaps()
        {
            for (int seed = 0; seed < 40; seed++)
            {
                var rnd = new Random(seed); Scene s = Tight(1.95);
                AvoidSolver.RunAll(new OverlapEngine(s), new LayoutSettings(), new FakeApplier());
                for (int i = 0; i < 12; i++) { double x = rnd.NextDouble() * 40 - 12, y = rnd.NextDouble() * 34 - 12; T.Line(s, x, y, x + 3, y + 1); }
                var e = new OverlapEngine(s); int before = e.DetectAll().Count;
                ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims.ToList(), e, new LayoutSettings { FirstRow = 4, RowSpacing = 3 }, noWorse: true), e, new FakeApplier());
                Assert.True(e.DetectAll().Count <= before);
            }
        }

        /// <summary>只選一部分標註時, 整組外移不得讓重疊變多; 沒有問題的標註不動。</summary>
        [Fact]
        public void RunAll_NeverWorseWithPartialSelection()
        {
            for (int seed = 0; seed < 40; seed++)
            {
                var rnd = new Random(seed); Scene s = Tight(rnd.Next(2) == 0 ? 1.95 : 2.6);
                foreach (DimModel d in s.Dims) d.Movable = rnd.Next(3) > 0;
                DimModel[] was = s.Dims.ToArray();
                AvoidResult r = AvoidSolver.RunAll(new OverlapEngine(s), new LayoutSettings(), new FakeApplier());
                Assert.True(r.After <= r.Before);
                for (int i = 0; i < was.Length; i++)
                {
                    if (!was[i].Movable) Assert.Same(was[i], s.Dims[i]);
                    Assert.Equal((was[i].P1, was[i].P2), (s.Dims[i].P1, s.Dims[i].P2));
                }
            }
            var ok = new Scene(); T.Dim(ok, new V2(0, 0), new V2(50, 0), 25);
            Assert.Equal(0, AvoidSolver.RunAll(new OverlapEngine(ok), new LayoutSettings(), new FakeApplier()).Rows);
        }

        [Fact]
        public void Diameter_TurnsAroundCenterIntoFreeSpace()
        {
            var s = new Scene(); V2 c = new V2(50, 50), u = new V2(1, 0);
            var d = new DimModel { Kind = DimKind.Radial, Target = true, Movable = true, HasText = true, Scale = 1, TextHeight = 3.5, Dir = u,
                Center = c, Radius = 5, P1 = c - u * 5, P2 = c + u * 5, LinePt = c + u * 5, Text = new Obb(c + u * 14, u, 4, 1.75) };
            d.Lines.Add(new DimSeg(new Seg(c - u * 5, c + u * 9), LineKind.DimLine));
            s.Dims.Add(d);
            for (double y = 47; y <= 53; y += 1) T.Line(s, 60, y, 90, y);
            AvoidResult r = T.Solve(s);
            Assert.Equal(0, r.After);
            Assert.Equal(1, r.Used[Strategy.Turn]);
            DimModel n = s.Dims[0];
            Assert.Equal(5, (n.P2 - c).Length, 9); Assert.Equal(10, (n.P2 - n.P1).Length, 9);
            Assert.Equal(0, (n.Text.C - c).Cross(n.Dir), 6);     // 文字仍在自己的引線上
        }

        /// <summary>各種標註比例下, 經 ScaleFor 修正後都必須全部避開。</summary>
        [Theory]
        [InlineData(0.04)] [InlineData(0.1)] [InlineData(0.2)] [InlineData(0.4)] [InlineData(0.8)] [InlineData(1)] [InlineData(2)] [InlineData(16)]
        public void SmallPlateLargeText_Clears(double dimScale)
        {
            var (before, r, s) = Auto(new LayoutSettings().ScaleFor(dimScale, H));
            Assert.True(before > 30);
            Assert.Equal(0, r.After);
        }

        [Fact]
        public void ScaleFor_FollowsTextHeightOnlyWhenImplausible()
        {
            var s = new LayoutSettings();
            Assert.Equal(20, s.ScaleFor(20, 50));       // 公制 1:20, 2.5 mm 字
            Assert.Equal(10, s.ScaleFor(10, 35));       // 3.5 mm 字
            Assert.Equal(20, s.ScaleFor(1, 50));        // DIMSCALE=1, 字高直接設為 50
            Assert.Equal(0.8, s.ScaleFor(16, 2), 9);    // 英制: 1/8 英寸字, 比例 16
            s.ScaleOverride = 7;
            Assert.Equal(7, s.ScaleFor(16, 2));
        }
    }
}
