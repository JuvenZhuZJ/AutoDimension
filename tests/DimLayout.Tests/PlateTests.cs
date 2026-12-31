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
            T.Shift(s, ArrangePlanner.Plan(s.Dims, new OverlapEngine(s), set).Shifts);
            T.Shift(s, AlignPlanner.SnapRows(s.Dims, set));
            int mid = new OverlapEngine(s).DetectAll().Count;
            AvoidResult r = T.Solve(s, set);
            _out.WriteLine($"scale {scale}: {before} -> arrange {mid} -> {r.After}; moved {r.Moved.Count} iter {r.Iterations} " + string.Join(",", r.Used.Select(k => k.Key + "=" + k.Value)));
            foreach (Conflict c in r.Remaining) _out.WriteLine($"  {c.Kind} {c.A} {c.B}");
            return (before, r, s);
        }

        /// <summary>比例與字高不相稱時無法完全避開, 但部分改善仍應減少重疊。</summary>
        [Fact]
        public void TinyScale_CannotClearButImproves()
        {
            var (_, r, _) = Auto(0.04);
            Assert.InRange(r.After, 1, r.Before - 5);
        }

        /// <summary>各種標註比例下, 經 ScaleFor 修正後都必須全部避開。</summary>
        [Theory]
        [InlineData(0.04)] [InlineData(0.1)] [InlineData(0.2)] [InlineData(0.4)] [InlineData(0.8)] [InlineData(1)] [InlineData(2)] [InlineData(16)]
        public void SmallPlateLargeText_Clears(double dimScale)
        {
            var (before, r, s) = Auto(new LayoutSettings().ScaleFor(dimScale, H));
            Assert.True(before > 30);
            Assert.Equal(0, r.After);
            Assert.True(r.Moved.Count > 0);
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
