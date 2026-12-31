using System;
using System.Collections.Generic;
using System.Linq;
using DimLayout.Core;
using Xunit;

namespace DimLayout.Tests
{
    /// <summary>堆疊分數文字的空白角落。尺寸為虛構。</summary>
    public class TextShapeTests
    {
        private static V2 P(double x, double y) => new V2(x, y);

        /// <summary>整數(含直徑符號) x -10..0, y -2..2; 空隙 0..1; 分數 x 1..10, y -5..5, 由分子、分數線、分母組成。</summary>
        private static readonly Box[] Pieces =
            { new Box(-10, -2, 0, 2), new Box(2, 0.8, 9, 5), new Box(1, 0, 10, 0), new Box(2, -5, 9, -0.8) };

        private static DimModel Dim(Scene s, V2 c, double angle, bool shape = true)
        {
            V2 u = P(1, 0).Rotate(angle);
            var box = new Obb(c, u, 10, 5);
            var d = new DimModel { Index = s.Dims.Count, Kind = DimKind.Radial, HasText = true, Text = box, TextHeight = 4, Dir = u, Target = true, Movable = true, LinePt = c - u * 30, P2 = c - u * 30, P1 = c - u * 40 };
            if (shape) d.TextColumns = TextShape.Columns(box, Pieces.Select(b => new Obb(box.C + u * ((b.MinX + b.MaxX) / 2) + u.Perp * ((b.MinY + b.MaxY) / 2), u, (b.MaxX - b.MinX) / 2, (b.MaxY - b.MinY) / 2)));
            s.Dims.Add(d);
            return d;
        }
        /// <summary>線段以文字的局部座標給出。</summary>
        private static int Hits(double angle, bool shape, double x0, double y0, double x1, double y1)
        {
            var s = new Scene(); DimModel d = Dim(s, P(200, 100), angle, shape);
            V2 W(double x, double y) => d.Text.C + d.Text.U * x + d.Text.V * y;
            V2 a = W(x0, y0), b = W(x1, y1);
            T.Line(s, a.X, a.Y, b.X, b.Y);
            return new OverlapEngine(s).DetectAll().Count;
        }

        [Theory]
        [InlineData(0)] [InlineData(45)] [InlineData(-60)] [InlineData(180)]
        public void EmptyCornerIsNotAnOverlap_CharactersAndGapsAre(double deg)
        {
            double a = deg * Math.PI / 180;
            // 斜線削過整數上方的空白角落: 以前誤報
            Assert.Equal(1, Hits(a, false, -14, 0, -2, 12)); Assert.Equal(0, Hits(a, true, -14, 0, -2, 12));
            Assert.Equal(0, Hits(a, true, -10, 3, 0, 3)); Assert.Equal(0, Hits(a, true, -10, -3, 0, -3));
            // 真正的重疊
            Assert.Equal(1, Hits(a, true, -10, 1, -5, 1));      // 壓在整數上
            Assert.Equal(1, Hits(a, true, 0.5, -9, 0.5, 9));    // 從整數與分數之間穿過
            Assert.Equal(1, Hits(a, true, 0, -9, 0, 9)); Assert.Equal(1, Hits(a, true, 1, -9, 1, 9));   // 恰好在接縫上
            Assert.Equal(1, Hits(a, true, -4, -9, -4, 9));      // 從同一段的兩個字元之間穿過
            Assert.Equal(1, Hits(a, true, -20, 0.4, 20, 0.4));  // 從分子與分數線之間穿過
            Assert.Equal(1, Hits(a, true, 3, 4, 8, 4));         // 壓在分子上
            Assert.Equal(1, Hits(a, true, -20, 3, 20, 3));      // 越過空白處後壓到分子
        }

        [Fact]
        public void OnlyRemovesFalseOnes_NeverMissesACharacter()
        {
            var r = new Random(5); int fewer = 0;
            for (int i = 0; i < 4000; i++)
            {
                double A() => r.NextDouble() * 40 - 20;
                double x0 = A(), y0 = A(), x1 = A(), y1 = A(), ang = r.NextDouble() * 6;
                int box = Hits(ang, false, x0, y0, x1, y1), shape = Hits(ang, true, x0, y0, x1, y1);
                Assert.True(shape <= box);
                if (shape < box) fewer++;
                // 線段碰到任何一段字元(收縮後)就必須報告
                bool ink = Pieces.Where(b => b.MaxY > b.MinY).Any(b => Geo.Overlap(new Obb(P((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2), P(1, 0), (b.MaxX - b.MinX) / 2 - 0.21, (b.MaxY - b.MinY) / 2 - 0.21), new Seg(P(x0, y0), P(x1, y1))));
                if (ink) Assert.Equal(1, shape);
            }
            Assert.True(fewer > 50);
        }

        [Fact]
        public void TwoTexts_CornersMayMeet_CharactersMayNot()
        {
            int N(double dx, double dy) { var s = new Scene(); Dim(s, P(0, 0), 0); Dim(s, P(dx, dy), 0); return new OverlapEngine(s).DetectAll().Count; }
            Assert.Equal(0, N(-11.5, 7.5));     // 右下的分數嵌在另一個整數上方的空白處
            Assert.Equal(1, N(-11.5, 5)); Assert.Equal(1, N(0, 6)); Assert.Equal(1, N(3, 0));
        }

        [Fact]
        public void Columns_FallBackToWholeBox()
        {
            var box = new Obb(P(0, 0), P(1, 0), 10, 5);
            Obb B(double x0, double y0, double x1, double y1) => new Obb(P((x0 + x1) / 2, (y0 + y1) / 2), P(1, 0), (x1 - x0) / 2, (y1 - y0) / 2);
            Assert.Null(TextShape.Columns(box, new Obb[0]));
            Assert.Null(TextShape.Columns(box, new[] { B(-10, -5, 10, 5) }));
            Assert.Null(TextShape.Columns(box, new[] { B(-10, -2, 0, 2) , B(0, -2, 2, 5) }));       // 少了一段
            Assert.Null(TextShape.Columns(box, new[] { B(20, -2, 30, 2), B(31, -5, 40, 5) }));      // 位置對不上
            Assert.Null(TextShape.Columns(box, new[] { B(-10, -5, 0, 5), B(0, -5, 10, 5) }));       // 沒有空白角落
        }

        [Fact]
        public void Avoid_LeavesDimAloneWhenOnlyCornerIsTouched()
        {
            foreach (bool shape in new[] { false, true })
            {
                var s = new Scene(); Dim(s, P(0, 0), 0, shape); T.Line(s, -14, 0, -2, 12);
                AvoidResult r = T.Solve(s);
                Assert.Equal(shape ? 0 : 1, r.Before); Assert.Equal(shape ? 0 : 1, r.Moved.Count); Assert.Equal(0, r.After);
            }
        }
    }
}
