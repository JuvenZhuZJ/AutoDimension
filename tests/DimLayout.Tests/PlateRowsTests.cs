using System;
using System.Collections.Generic;
using System.Linq;
using DimLayout.Core;
using Xunit;

namespace DimLayout.Tests
{
    /// <summary>
    /// 一鍵排版後各側應成整齊的排: 首尾相接的小尺寸同在內排, 總尺寸在外。板和標註的尺寸均為虛構。
    /// 上方五個相接(後兩個原在總尺寸之外)加總尺寸; 下方三個相接(左邊一個畫在板內, 中間一個離得很遠); 右側三個相接, 最上面的很短而且文字離箭頭很遠。
    /// </summary>
    public class PlateRowsTests
    {
        private const double H = 2, Wide = 31, High = 12;    // 字高、板寬、板高

        private static DimModel Dim(Scene s, double a, double b, bool vertical, double line, double measured, double? at = null)
        {
            V2 Q(double t, double v) => vertical ? new V2(v, t) : new V2(t, v);
            V2 dir = vertical ? new V2(0, 1) : new V2(1, 0), up = vertical ? new V2(-1, 0) : new V2(0, 1);
            double sign = Math.Sign(line - measured), c = at ?? (a + b) / 2, hw = 1.8 * H / 2;
            var d = new DimModel
            {
                Index = s.Dims.Count, Label = "D" + s.Dims.Count, Kind = DimKind.Linear, Target = true, Movable = true, HasText = true, Scale = H / 2.5, TextHeight = H,
                Dir = dir, P1 = Q(a, measured), P2 = Q(b, measured), LinePt = Q(b, line), TextPlace = TextPlace.Above, TextOffset = 0.3 * H,
                Text = new Obb(Q(c, line) + up * (1.3 * H), dir, hw, H)
            };
            d.Lines.Add(new DimSeg(new Seg(Q(a, line), Q(b, line)), LineKind.DimLine));
            foreach (double t in new[] { a, b }) d.Lines.Add(new DimSeg(new Seg(Q(t, measured + sign * 0.25 * H), Q(t, line + sign * 0.5 * H)), LineKind.ExtLine));
            if (c > b) d.Lines.Add(new DimSeg(new Seg(Q(b, line), Q(c + hw, line)), LineKind.Tail));
            s.Dims.Add(d);
            return d;
        }
        private static Scene Plate()
        {
            var s = new Scene();
            void Rect(double x0, double y0, double x1, double y1) { T.Line(s, x0, y0, x1, y0); T.Line(s, x1, y0, x1, y1); T.Line(s, x1, y1, x0, y1); T.Line(s, x0, y1, x0, y0); }
            Rect(0, 0, Wide, High); Rect(-60, -60, 90, 80);        // 板, 和不相連的圖框
            double[] x = { 0, 6, 12, 23, 28, Wide }, line = { 6, 6, 6, 15, 18 };
            for (int i = 0; i < 5; i++) Dim(s, x[i], x[i + 1], false, High + line[i], High);    // 0-4
            Dim(s, 0, Wide, false, High + 10, High);                                             // 5 總尺寸
            Dim(s, 0, 9, false, 6, 0); Dim(s, 9, 18, false, -17, 0); Dim(s, 18, Wide, false, -7, 0);          // 6-8
            Dim(s, 0, 5, true, Wide + 5, Wide); Dim(s, 5, 10.5, true, Wide + 5, Wide); Dim(s, 10.5, High, true, Wide + 5, Wide, High + 4 * H);   // 9-11
            return s;
        }

        /// <summary>模擬 AutoCAD 對文字移動的反應: 0 全部接受; 1 Keep 失敗; 2 Keep 時文字留在原處; 3 任何移動文字的要求都失敗。</summary>
        private sealed class Cad : FakeApplier
        {
            public int Mode;
            public override DimModel Apply(DimModel o, Move m)
            {
                DimModel g = base.Apply(o, m);
                if (Mode == 0 || !m.MovesText || o.Kind != DimKind.Linear) return g;
                if (Mode == 3) return null;
                double c = g.Text.C.Dot(o.Dir), a = o.P1.Dot(o.Dir), b = o.P2.Dot(o.Dir);
                if (m.Mode != TextMode.Keep || (c >= Math.Min(a, b) && c <= Math.Max(a, b))) return g;
                return Mode == 1 ? null : o.Simulate(new Move(0, 0, m.Offset, TextMode.Keep));
            }
        }

        private static AvoidResult Auto(Scene s, bool switched, int cad)
        {
            var e = new OverlapEngine(s); var set = new LayoutSettings(); var ap = new Cad { Mode = cad };
            List<DimModel> Mine() => s.Dims.Where(d => d.Movable).ToList();
            ArrangePlanner.Execute(ArrangePlanner.Plan(Mine(), e, set, noWorse: switched), e, ap);
            foreach (LineShift k in AlignPlanner.SnapRows(Mine(), set)) e.Replace(s.Dims[k.Dim].Simulate(new Move(0, 0, k.Delta.Dot(s.Dims[k.Dim].Outward), TextMode.Keep)));
            return AvoidSolver.RunAll(e, set, ap);
        }
        private static double Out(DimModel d) => d.Dir.X > 0.5 ? (d.LinePt.Y > High / 2 ? d.LinePt.Y - High : -d.LinePt.Y) : d.LinePt.X - Wide;

        [Theory]
        [InlineData(false, 0)] [InlineData(false, 1)] [InlineData(false, 2)] [InlineData(false, 3)]
        [InlineData(true, 0)] [InlineData(true, 1)] [InlineData(true, 2)] [InlineData(true, 3)]
        public void SmallInsideOverallOutside_EvenRows(bool switched, int cad)
        {
            Scene s = Plate();
            AvoidResult r = Auto(s, switched, cad);
            void Row(params int[] k) => Assert.All(k, i => Assert.Equal(Out(s.Dims[k[0]]), Out(s.Dims[i]), 6));
            Row(0, 1, 2, 3, 4); Row(6, 7, 8); Row(9, 10, 11);
            Assert.True(Out(s.Dims[5]) >= Out(s.Dims[0]) + 2 * H);                      // 總尺寸在外
            Assert.All(new[] { 6, 7, 8 }, i => Assert.True(s.Dims[i].LinePt.Y < -H));   // 都在板的下方
            Assert.All(s.Dims, d => Assert.False(RowText.Strayed(RowText.Measure(d, d.Dir, d.Outward)), d.Label));
            if (cad == 3) return;       // 文字完全不能移動時只保證各排整齊
            Assert.Equal(0, r.After);
            DimModel t = s.Dims[11];
            Assert.InRange(t.Text.C.Y - t.Text.HW - High, 0, H);                        // 緊靠自己的箭頭
            // 再執行一次, 標註線不變
            var before = s.Dims.Select(d => d.LinePt).ToList();
            Auto(s, switched, cad);
            Assert.All(before.Zip(s.Dims, (a, d) => (a - d.LinePt).Length), x => Assert.InRange(x, 0, 1e-6));
        }

        /// <summary>很短的標註, 文字在箭頭外很遠或離標註線太遠、或在非慣用側: 整理後緊靠自己的箭頭, 並在慣用側。</summary>
        [Theory]
        [InlineData(false, 0)] [InlineData(true, 0)] [InlineData(false, 1)] [InlineData(true, 1)] [InlineData(false, 2)] [InlineData(true, 2)]
        public void ShortDims_TextCloseToOwnArrows_OnUsualSide(bool vertical, int cad)
        {
            foreach (bool switched in new[] { false, true })
                foreach (bool low in new[] { true, false })
                    foreach (double far in new[] { 1, 3, 6 })
                        foreach (double side in new[] { 1.3, 1.8, 2.4, -1.3, -2.2 })
                        {
                            var s = new Scene();
                            double line = vertical ? -6 : 6;       // 板的左側, 或上方
                            DimModel d = Dim(s, low ? 0 : 13, low ? 2 : 15, vertical, line, 0, low ? -far * H : 15 + far * H);
                            Dim(s, low ? 2 : 0, low ? 15 : 13, vertical, line, 0);
                            V2 up = vertical ? new V2(-1, 0) : new V2(0, 1);
                            d.Text = new Obb(d.Text.C + up * ((side - 1.3) * H), d.Dir, d.Text.HW, d.Text.HH);
                            Auto(s, switched, cad);
                            RowText.Item t = RowText.Measure(s.Dims[0], d.Dir, up);
                            double gap = low ? t.Lo - (t.Along + t.W) : t.Along - t.W - t.Hi;
                            Assert.InRange(gap, 0, 0.5 * H);
                            Assert.InRange(t.Side - t.R, 0, 0.6 * H);      // 慣用側, 靠近標註線
                        }
        }

        [Fact]
        public void UnselectedDimsStay()
        {
            for (int k = 0; k < 12; k++)
            {
                Scene s = Plate(); DimModel d = s.Dims[k]; d.Target = d.Movable = false;
                Auto(s, true, k % 3);
                Assert.Same(d, s.Dims[k]);
            }
        }

        [Fact]
        public void DimInsidePlateWithoutNeighbourStays()
        {
            Scene s = Plate();
            DimModel hole = Dim(s, 11, 16, false, 5, 2);     // 與下方三個都不相接
            List<DimModel> f = SideFixer.Fix(s.Dims.ToList(), new OverlapEngine(s));
            Assert.Same(hole, f[12]);
            Assert.Equal(new[] { 6 }, Enumerable.Range(0, 13).Where(i => !ReferenceEquals(f[i], s.Dims[i])));   // 只有板內相接的那個換側, 圖框不影響判斷
            Assert.True(f[6].LinePt.Y < 0);
            // 換側後尺寸界線從測量點朝外, 與測量點的間隙不變
            foreach (DimSeg g in f[6].Lines.Where(x => x.Kind == LineKind.ExtLine))
            {
                Assert.Equal(-0.25 * H, Math.Max(g.Seg.A.Y, g.Seg.B.Y), 9);
                Assert.Equal(f[6].LinePt.Y - 0.5 * H, Math.Min(g.Seg.A.Y, g.Seg.B.Y), 9);
            }
        }

        [Fact]
        public void Avoid_NeverPullsOneDimOutOfItsRow()
        {
            // 三個相接的標註同排, 中間的標註線壓到外面的一條線: 不能單獨外移
            var s = new Scene();
            for (int i = 0; i < 3; i++) Dim(s, i * 10, i * 10 + 10, false, 6, 0);
            Dim(s, 0, 30, false, 12, 0);
            T.Line(s, 12, 9, 18, 9);
            new AvoidSolver(new OverlapEngine(s), new LayoutSettings(), new Cad { Mode = 3 }).Run();
            Assert.All(s.Dims.Take(3), d => Assert.Equal(6, d.LinePt.Y, 9));
        }
    }
}
