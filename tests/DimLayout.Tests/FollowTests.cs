using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DimLayout.Core;
using Xunit;

namespace DimLayout.Tests
{
    /// <summary>圖形移動後標註跟隨。圖形為虛構, 尺寸隨意設定。</summary>
    public class FollowTests
    {
        private const double Tol = 0.05;
        private static V2 P(double x, double y) => new V2(x, y);

        /// <summary>帶孔的板(一個圖塊), 四邊都有標註。</summary>
        private static FollowPart Plate(V2 o)
        {
            var p = new FollowPart();
            V2[] c = { o, o + P(130, 0), o + P(130, 70), o + P(0, 70) };
            for (int i = 0; i < 4; i++) { p.Segs.Add(new Seg(c[i], c[(i + 1) % 4])); p.Marks.Add(c[i]); }
            foreach (double x in new[] { 20.0, 45, 70, 95 })
                foreach (double y in new[] { 15.0, 52 })
                {
                    p.Marks.Add(o + P(x, y));
                    p.Segs.AddRange(Geo.FlattenArc(o + P(x, y), 4, 0, 2 * Math.PI));
                }
            return p;
        }
        private static List<FollowDim> Dims(V2 o, int first = 0)
        {
            var r = new List<FollowDim>();
            void D(double a, double b, double c, double d) => r.Add(new FollowDim(first + r.Count, o + P(a, b), o + P(c, d)));
            D(0, 0, 20, 15); D(20, 15, 45, 15); D(45, 15, 70, 15); D(70, 15, 95, 15); D(95, 15, 130, 0); D(0, 0, 130, 0);   // 下
            D(0, 70, 20, 52); D(20, 52, 95, 52); D(95, 52, 130, 70);                                                       // 上
            D(0, 0, 20, 15); D(20, 15, 20, 52); D(0, 0, 0, 70);                                                             // 左
            D(130, 0, 95, 15); D(95, 15, 95, 52); D(130, 0, 130, 70);                                                       // 右
            return r;
        }
        private static FollowPart Moved(FollowPart p, params V2[] offsets) { p.Offsets.AddRange(offsets); return p; }

        [Theory]
        [InlineData(-12, 0)] [InlineData(3, 7)] [InlineData(0, -40)] [InlineData(400, 300)]
        [InlineData(-25, 0)]    // 等於孔距: 個別標註在新舊位置都對得上, 應跟隨其他標註
        [InlineData(25, 0)]
        public void Known_WholeDetailFollows_OthersStay(double dx, double dy)
        {
            V2 off = P(dx, dy);
            var dims = Dims(P(0, 0)); int n = dims.Count;
            dims.AddRange(Dims(P(1000, 0), n)); dims.AddRange(Dims(P(0, 500), 2 * n));      // 其他圖框中相同的細部
            var still = new[] { Plate(P(1000, 0)), Plate(P(0, 500)) };
            FollowResult r = FollowPlanner.Known(dims, new[] { Moved(Plate(off), off) }, still, Tol);
            Assert.Equal(FollowState.Moved, r.State);
            Assert.Equal(Enumerable.Range(0, n), r.Moves.Select(m => m.dim).OrderBy(i => i));
            Assert.All(r.Moves, m => Assert.Equal(off, m.offset));
        }

        [Fact]
        public void Known_SecondRunAndDimsMovedTogether_DoNothing()
        {
            // 標註已經在新位置(按過一次, 或使用者把標註一起移動了, 或關聯標註自己跟上)
            foreach (V2 off in new[] { P(-12, 0), P(-25, 0), P(5, 5) })
                Assert.Empty(FollowPlanner.Known(Dims(off), new[] { Moved(Plate(off), off) }, new FollowPart[0], Tol).Moves);
        }

        [Fact]
        public void Known_MovedTwice_UsesPositionWhereDimsWereLeft()
        {
            // 圖形 0 -> A -> B。標註留在 0 或 A 都能跟到 B; 按過之後復原也能再次執行
            V2 a = P(-12, 0), b = P(-12, 9);
            var part = new[] { Moved(Plate(b), b, b - a) };
            Assert.All(FollowPlanner.Known(Dims(P(0, 0)), part, new FollowPart[0], Tol).Moves, m => Assert.Equal(b, m.offset));
            FollowResult r = FollowPlanner.Known(Dims(a), part, new FollowPart[0], Tol);
            Assert.Equal(15, r.Moves.Count); Assert.All(r.Moves, m => Assert.Equal(b - a, m.offset));
        }

        [Fact]
        public void Known_LooseAndBetween()
        {
            V2 off = P(-12, 4); var dims = Dims(P(0, 0)); int n = dims.Count;
            dims.Add(new FollowDim(n, P(0, 0), P(33.3, 31)));            // 一點不在任何圖形上, 但在板的範圍內: 跟隨
            dims.Add(new FollowDim(n + 1, P(130, 0), P(300, 0)));        // 另一點在沒有移動的圖形上: 不動並計數
            dims.Add(new FollowDim(n + 2, P(300, 0), P(300, 50)));       // 與移動的圖形無關
            var other = new FollowPart(); other.Segs.Add(new Seg(P(300, 0), P(300, 50))); other.Marks.Add(P(300, 0)); other.Marks.Add(P(300, 50));
            FollowResult r = FollowPlanner.Known(dims, new[] { Moved(Plate(off), off) }, new[] { other }, Tol);
            Assert.Equal(Enumerable.Range(0, n + 1), r.Moves.Select(m => m.dim).OrderBy(i => i));
            Assert.Equal(1, r.Between);
        }

        [Fact]
        public void Known_MovingOnlyTheBorder_MovesNoDims()
        {
            // 只移動了圖框, 細部留在原處: 圖框範圍內的標註不能跟著走
            var border = new FollowPart(); V2 off = P(-10, 0);
            V2[] c = { P(-100, -100), P(400, -100), P(400, 300), P(-100, 300) };
            for (int i = 0; i < 4; i++) { border.Segs.Add(new Seg(c[i] + off, c[(i + 1) % 4] + off)); border.Marks.Add(c[i] + off); }
            Assert.Empty(FollowPlanner.Known(Dims(P(0, 0)), new[] { Moved(border, off) }, new[] { Plate(P(0, 0)) }, Tol).Moves);
        }

        [Fact]
        public void Known_DetailDrawnAsSeparateObjects()
        {
            V2 off = P(-12, 5); FollowPart all = Plate(off);
            var parts = all.Segs.Select(s => { var p = new FollowPart(); p.Segs.Add(s); p.Offsets.Add(off); return p; }).ToList();
            foreach (V2 m in all.Marks) { var p = new FollowPart(); p.Marks.Add(m); p.Offsets.Add(off); parts.Add(p); }
            Assert.Equal(15, FollowPlanner.Known(Dims(P(0, 0)), parts, new FollowPart[0], Tol).Moves.Count);
        }

        [Theory]
        [InlineData(-12, 0)] [InlineData(3, 7)] [InlineData(-25, 0)] [InlineData(60, -45)]
        public void Infer_FromSelectedDims(double dx, double dy)
        {
            V2 off = P(dx, dy);
            var parts = new[] { Plate(off), Plate(P(1000, 0)) };
            FollowResult r = FollowPlanner.Infer(Dims(P(0, 0)), parts, Tol, 260);
            Assert.Equal(FollowState.Moved, r.State);
            Assert.Equal(15, r.Moves.Count);
            Assert.All(r.Moves, m => Assert.True((m.offset - off).Length < 1e-9));
        }

        [Fact]
        public void Infer_DimToAnotherDetailStays()
        {
            var dims = Dims(P(0, 0)); dims.Add(new FollowDim(15, P(130, 0), P(300, 0)));
            var other = new FollowPart(); other.Marks.Add(P(300, 0));
            FollowResult r = FollowPlanner.Infer(dims, new[] { Plate(P(-12, 0)), other }, Tol, 260);
            Assert.Equal(15, r.Moves.Count); Assert.Equal(1, r.Between); Assert.DoesNotContain(r.Moves, m => m.dim == 15);
        }

        [Fact]
        public void Infer_RefusesWhenNotCertain()
        {
            Assert.Equal(FollowState.InPlace, FollowPlanner.Infer(Dims(P(0, 0)), new[] { Plate(P(0, 0)) }, Tol, 260).State);
            Assert.Equal(FollowState.NotFound, FollowPlanner.Infer(Dims(P(0, 0)), new[] { Plate(P(900, 0)) }, Tol, 260).State);
            // 兩邊各有一個相同的板, 無法判斷屬於哪一個
            FollowResult two = FollowPlanner.Infer(Dims(P(0, 0)), new[] { Plate(P(-150, 0)), Plate(P(150, 0)) }, Tol, 260);
            Assert.Equal(FollowState.Unclear, two.State); Assert.Empty(two.Moves);
            // 只有一個標註, 兩點在等距孔上
            var holes = new FollowPart(); for (int i = 0; i < 6; i++) holes.Marks.Add(P(i * 25, 3));
            Assert.Empty(FollowPlanner.Infer(new[] { new FollowDim(0, P(50, 0), P(75, 0)) }, new[] { holes }, Tol, 200).Moves);
        }

        [Fact]
        public void Pose_OnlyTranslation()
        {
            var a = new Pose("塊", P(0, 0), P(1, 0), P(0, 1));
            Assert.Equal(P(-3, 2), a.To(new Pose("塊", P(-3, 2), P(-2, 2), P(-3, 3))));
            Assert.Equal(P(0, 0), a.To(new Pose("塊", P(0, 0), P(1, 0), P(0, 1))));
            Assert.Null(a.To(new Pose("塊", P(0, 0), P(0, 1), P(-1, 0))));      // 旋轉
            Assert.Null(a.To(new Pose("別的", P(-3, 2), P(-2, 2), P(-3, 3))));
        }

        [Fact]
        public void Settings_OldAutomaticModeIsIgnored()
        {
            string f = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xml");
            try
            {
                File.WriteAllText(f, "<LayoutSettings><Version>3</Version><TextGap>2</TextGap><AutoLayout>Full</AutoLayout><SmallStyle>S</SmallStyle></LayoutSettings>");
                LayoutSettings s = LayoutSettings.Load(f);
                Assert.Equal((2.0, "S"), (s.TextGap, s.SmallStyle));    // 其餘設定照常讀取
                s.Save(f);
                Assert.DoesNotContain("AutoLayout", File.ReadAllText(f));
            }
            finally { File.Delete(f); }
        }
    }
}
