using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DimLayout.Core;
using Xunit;
using Xunit.Abstractions;

namespace DimLayout.Tests
{
    public class CoreTests
    {
        private readonly ITestOutputHelper _out;
        public CoreTests(ITestOutputHelper o) => _out = o;
        private static V2 P(double x, double y) => new V2(x, y);
        private static List<Conflict> Detect(Scene s) => new OverlapEngine(s).DetectAll();

        // ---------- 幾何 ----------
        [Fact]
        public void RotatedBoxes_BoundingBoxesOverlapButBoxesDoNot()
        {
            V2 u = P(1, 1);
            var a = new Obb(P(0, 0), u, 10, 1);
            var b = new Obb(P(3, -3), u, 10, 1); // 平行錯開 4.24, 大於半高之和 2
            Assert.True(a.Box.Intersects(b.Box));
            Assert.False(Geo.Overlap(a, b));
            Assert.True(Geo.Overlap(a, b.Move(P(-2, 2))));
        }

        [Fact]
        public void SegmentThroughBox()
        {
            var r = new Obb(P(0, 0), P(1, 1), 5, 1);
            Assert.True(Geo.Overlap(r, new Seg(P(-10, 0), P(10, 0))));
            Assert.True(Geo.Overlap(r, new Seg(P(0, 0), P(0.1, 0))));      // 完全在內
            Assert.False(Geo.Overlap(r, new Seg(P(3, -3), P(6, 0))));      // 平行於長邊且在外
            Assert.False(Geo.Overlap(r, new Seg(P(3, 0), P(10, -7))));
        }

        [Fact]
        public void ContinuedDimLines_TouchingEndsAreNotOverlap()
        {
            var a = new Seg(P(0, 0), P(10, 0));
            Assert.False(Geo.LinesOverlap(a, new Seg(P(10, 0), P(20, 0)), 0.1, 0.1));
            Assert.True(Geo.LinesOverlap(a, new Seg(P(8, 0), P(20, 0)), 0.1, 0.1));
            Assert.True(Geo.LinesOverlap(a, new Seg(P(5, -5), P(5, 5)), 0.1, 0.1));
            Assert.False(Geo.LinesOverlap(a, new Seg(P(5, 0), P(5, 5)), 0.1, 0.1)); // T 形接觸
        }

        [Fact]
        public void Grid_MatchesBruteForce()
        {
            var rnd = new Random(7);
            var g = new SpatialGrid(5);
            var all = new List<GridItem>();
            for (int i = 0; i < 2000; i++)
            {
                V2 a = P(rnd.NextDouble() * 400 - 200, rnd.NextDouble() * 400 - 200);
                double len = i % 50 == 0 ? 300 : 12;
                V2 b = a + P(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * len;
                all.Add(i % 3 == 0 ? g.AddText(i, new Obb(a, b - a, 6, 2), true) : g.AddSegment(i, new Seg(a, b), LineKind.Tail, true));
            }
            foreach (GridItem it in all.Where((_, i) => i % 7 == 0).ToList()) { g.Remove(it); all.Remove(it); }
            var res = new List<GridItem>();
            for (int k = 0; k < 500; k++)
            {
                var r = new Obb(P(rnd.NextDouble() * 400 - 200, rnd.NextDouble() * 400 - 200), P(1, k), 8, 3);
                bool Hit(GridItem i) => i.IsText ? Geo.Overlap(r, i.Obb) : Geo.Overlap(r, i.Seg);
                g.Query(r.Box, res);
                Assert.Equal(all.Where(Hit).Select(i => i.Owner).OrderBy(x => x), res.Where(Hit).Select(i => i.Owner).OrderBy(x => x));
            }
        }

        // ---------- 偵測 ----------
        [Fact]
        public void Detect_FourKinds()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(5, 0), 10);        // 文字比尺寸寬, 與鄰居文字、尺寸界線重疊
            T.Dim(s, P(5, 0), P(10, 0), 10);
            T.Line(s, 0, 12, 10, 12);              // 圖形穿過文字
            T.Dim(s, P(100, 0), P(150, 0), 10);
            T.Dim(s, P(120, 0), P(170, 0), 10);    // 標註線與上一條重合
            var kinds = Detect(s).Select(c => c.Kind).Distinct().OrderBy(k => k);
            Assert.Equal(new[] { ConflictKind.TextText, ConflictKind.TextLine, ConflictKind.TextGraphic, ConflictKind.LineLine }, kinds);
        }

        [Fact]
        public void Detect_CleanContinuedChainHasNoOverlap()
        {
            var s = new Scene();
            for (int i = 0; i < 10; i++) T.Dim(s, P(i * 30, 0), P(i * 30 + 30, 0), 10);
            Assert.Empty(Detect(s));
        }

        [Fact]
        public void Detect_OnlyReportsPairsTouchingSelection()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(50, 0), 10, target: false);
            T.Dim(s, P(0, 0), P(50, 0), 10, target: false);
            Assert.Empty(Detect(s));
            T.Dim(s, P(0, 0), P(50, 0), 10);
            Assert.NotEmpty(Detect(s));
        }

        // ---------- 對齊 ----------
        [Theory]
        [InlineData(0)] [InlineData(37)] [InlineData(90)] [InlineData(143)]
        public void Align_MovesOnlyParallelDimsAlongNormal(double deg)
        {
            double a = deg * Math.PI / 180;
            var s = new Scene();
            DimModel b = T.Dim(s, P(0, 0), P(50, 0).Rotate(a), 10);
            T.Dim(s, P(50, 0).Rotate(a), P(100, 0).Rotate(a), 17);
            T.Dim(s, P(100, 0).Rotate(a), P(50, 0).Rotate(a), 3);                 // 點序相反, 位於另一側
            T.Dim(s, P(0, 0), P(50, 0).Rotate(a + 0.3), 10);                      // 不平行
            List<LineShift> sh = AlignPlanner.ToLine(s.Dims.Skip(1), b.Dir, b.LinePt, out int skipped);
            Assert.Equal(1, skipped);
            Assert.Equal(2, sh.Count);
            foreach (LineShift k in sh)
            {
                DimModel d = s.Dims[k.Dim];
                Assert.Equal(0, k.Delta.Dot(d.Dir), 6);
                Assert.Equal(0, (d.LinePt + k.Delta - b.LinePt).Dot(b.Dir.Perp), 6);
            }
        }

        // ---------- 整理 ----------
        private static LayoutSettings Wide() => new LayoutSettings { FirstRow = 10, RowSpacing = 8 };

        [Theory]
        [InlineData(0, 1)] [InlineData(30, 1)] [InlineData(90, 20)] [InlineData(217, 20)]
        public void Arrange_SmallInsideTotalOutside(double deg, double scale)
        {
            double a = deg * Math.PI / 180;
            V2 R(double x, double y) => P(x, y).Rotate(a) * scale;
            var s = new Scene();
            void Ln(double x0, double y0, double x1, double y1) { V2 p = R(x0, y0), q = R(x1, y1); T.Line(s, p.X, p.Y, q.X, q.Y); }
            Ln(0, 0, 200, 0); Ln(0, -50, 200, -50);
            Ln(80, 0, 80, 3); Ln(80, 3, 120, 3); Ln(120, 3, 120, 0);     // 圖形上有 3mm 高的凸起
            Ln(-100, 200, 300, 200);                                       // 遠處圖框
            DimModel total = T.Dim(s, R(0, 0), R(200, 0), 5 * scale, 10 * scale, 3.5 * scale, scale);
            DimModel c1 = T.Dim(s, R(0, 0), R(60, 0), 23 * scale, 10 * scale, 3.5 * scale, scale);
            DimModel c2 = T.Dim(s, R(60, 0), R(200, 0), 23 * scale, 10 * scale, 3.5 * scale, scale);
            DimModel h1 = T.Dim(s, R(60, 0), R(80, 0), 31 * scale, 10 * scale, 3.5 * scale, scale);
            DimModel below = T.Dim(s, R(0, -50), R(200, -50), -4 * scale, 10 * scale, 3.5 * scale, scale);
            var e = new OverlapEngine(s);
            ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims, e, Wide()), e, new FakeApplier());
            double V(DimModel d) => s.Dims[d.Index].LinePt.Rotate(-a).Y / scale;
            Assert.Equal(13, V(h1), 6);     // 凸起 3 + 首排 10
            Assert.Equal(21, V(c1), 6);
            Assert.Equal(21, V(c2), 6);     // 連續標註保持在同一排
            Assert.Equal(29, V(total), 6);
            Assert.Equal(-60, V(below), 6); // 另一側獨立成組
        }

        [Fact]
        public void Arrange_SeparatesViews()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(100, 0), 30);
            T.Dim(s, P(0, -300), P(100, -300), 5);
            var e = new OverlapEngine(s);
            ArrangeResult r = ArrangePlanner.Plan(s.Dims, e, Wide());
            Assert.Equal(2, r.Clusters);
            ArrangePlanner.Execute(r, e, new FakeApplier());
            Assert.Equal(10, s.Dims[0].LinePt.Y, 6);
            Assert.Equal(-290, s.Dims[1].LinePt.Y, 6);
        }

        [Fact]
        public void Arrange_IsIdempotent()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(100, 0), 7); T.Dim(s, P(0, 0), P(40, 0), 9); T.Dim(s, P(20, 0), P(70, 0), 12);
            var e = new OverlapEngine(s);
            ArrangePlanner.Execute(ArrangePlanner.Plan(s.Dims, e, new LayoutSettings()), e, new FakeApplier());
            Assert.Empty(ArrangePlanner.Plan(s.Dims, e, new LayoutSettings()).Moves);
            Assert.Empty(AlignPlanner.SnapRows(s.Dims, new LayoutSettings()));
        }

        // ---------- 避讓 ----------
        [Theory]
        [InlineData(0)] [InlineData(33)] [InlineData(90)]
        public void Avoid_SlidesTextAlongLine(double deg)
        {
            double a = deg * Math.PI / 180;
            var s = new Scene();
            DimModel d = T.Dim(s, P(0, 0), P(100, 0).Rotate(a), 10);
            V2 p = P(48, -5).Rotate(a), q = P(48, 40).Rotate(a);
            T.Line(s, p.X, p.Y, q.X, q.Y);
            AvoidResult r = T.Solve(s);
            Assert.Equal((1, 0), (r.Before, r.After));
            Assert.Equal(1, r.Used[Strategy.SlideText]);
            V2 shift = s.Dims[0].Text.C - d.Text.C;
            Assert.Equal(0, shift.Dot(d.Dir.Perp), 6);
            // 理論最小位移: 半寬 5 + 間隙 1 - 線到中心的距離 2 = 4
            Assert.InRange(shift.Dot(d.Dir), 4 - 1e-6, 4.1);
        }

        [Fact]
        public void Avoid_FlipsWhenLineRunsAlongText()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(100, 0), 10);
            T.Line(s, -50, 12, 150, 12);
            AvoidResult r = T.Solve(s);
            Assert.Equal(0, r.After);
            Assert.Equal(1, r.Used[Strategy.FlipSide]);
            Assert.True(s.Dims[0].Text.C.Y < 10);
        }

        [Fact]
        public void Avoid_OffsetsDimLineForLineLineOverlap()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(50, 0), 10, movable: false);
            T.Dim(s, P(20, 0), P(90, 0), 10);
            AvoidResult r = T.Solve(s);
            Assert.Equal(0, r.After);
            Assert.True(r.Used.ContainsKey(Strategy.OffsetLine));
            Assert.Equal(P(20, 0).X, s.Dims[1].P1.X);
        }

        [Theory]
        [InlineData(DimKind.Radial)] [InlineData(DimKind.Linear)]
        public void Avoid_LeaderOnlyForNonLinear(DimKind kind)
        {
            var s = new Scene();
            // 上下兩側以及外移方向都是密集線, 只有更遠處有空白
            DimModel d = T.Dim(s, P(0, 0), P(100, 0), 10);
            d.Kind = kind;
            for (double y = 5; y <= 24; y += 1) T.Line(s, -100, y, 200, y);
            AvoidResult r = T.Solve(s, new LayoutSettings { MaxMove = 25 });
            Assert.False(kind == DimKind.Linear && r.Used.ContainsKey(Strategy.Leader));
            if (kind == DimKind.Radial) { Assert.Equal(0, r.After); Assert.Equal(1, r.Used[Strategy.Leader]); }
        }

        [Theory]
        [InlineData(100, 9, 100)] [InlineData(100, 9.7, 95)] [InlineData(100, 10, 90)] [InlineData(100, 10.8, 85)] [InlineData(100, 11.6, 80)]   // 間距 10, 字高 3.5 時需留 0.7
        [InlineData(100, 13, 100)]                                                                                    // 收窄到 80% 也放不下: 不收窄
        [InlineData(80, 8, 90)] [InlineData(85, 6, 100)]                                                              // 已收窄的按原寬度重新計算
        public void TextFit_CommonWidth(int now, double textWidth, int want)
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(10, 0), 10, textWidth); T.Dim(s, P(10, 0), P(90, 0), 10, textWidth);
            T.Dim(s, P(90, 0), P(93, 0), 10, textWidth);        // 很短的尺寸不影響結果
            Assert.Equal(want, TextFit.CommonWidth(s.Dims.Select(d => (d, now))));
        }

        [Fact]
        public void TextFit_StyleNames()
        {
            Assert.Equal("A_DL90", TextFit.StyleName("A", 90)); Assert.Equal("A_DL80", TextFit.StyleName("A_DL90", 80));
            Assert.Equal("A", TextFit.StyleName("A_DL90", 100)); Assert.Equal("A_DL7", TextFit.StyleName("A_DL7", 100));
        }

        [Fact]
        public void TextFit_BiggerStyle()
        {
            Assert.Equal("大", TextFit.BiggerStyle(new[] { ("小", 9, 2.0), ("大", 1, 3.0) }));
            Assert.Equal("中", TextFit.BiggerStyle(new[] { ("小", 9, 2.0), ("大", 1, 3.0), ("中", 5, 2.5) }));   // 較大的有幾個時取用得最多的
            Assert.Equal("乙", TextFit.BiggerStyle(new[] { ("甲", 3, 2.0), ("乙", 5, 2.0) }));                   // 字高相同
            Assert.Null(TextFit.BiggerStyle(new (string, int, double)[0]));
        }

        [Fact]
        public void TextFit_OnlyWhenMoreThanShortDims()
        {
            var s = new Scene();
            T.Dim(s, P(0, 0), P(5, 0), 10); T.Dim(s, P(5, 0), P(60, 0), 10);
            Assert.Empty(TextFit.TooBig(s.Dims));                                   // 只有很短的尺寸放不下
            T.Dim(s, P(60, 0), P(69, 0), 10); T.Dim(s, P(69, 0), P(78, 0), 10, movable: false);
            Assert.Equal(new[] { 0, 2 }, TextFit.TooBig(s.Dims));
        }

        [Theory]
        [InlineData(@"\A1;4{\H0.7x;\S7/8;}""", @"\A1;4{\H1.0x;\S7#8;}""", true)] [InlineData(@"4{\H1x;\S7/8;}", @"4{\H1x;\S13/16;}", false)]
        [InlineData("100", "100.0", false)] [InlineData("2x100 TYP", "2x100", false)] [InlineData("100", "100", true)]
        public void TextFit_SameText(string a, string b, bool same) => Assert.Equal(same, TextFit.SameText(a, b));

        [Fact]
        public void Avoid_UnsolvableStaysInPlace()
        {
            var s = new Scene();
            DimModel d = T.Dim(s, P(0, 0), P(100, 0), 10);
            for (double y = -60; y <= 80; y += 2) T.Line(s, -100, y, 200, y);
            AvoidResult r = T.Solve(s);
            Assert.Equal(r.Before, r.After);
            Assert.Empty(r.Moved);
            Assert.Same(d, s.Dims[0]);
        }

        [Fact]
        public void Avoid_NeverMovesLockedOrUnselected()
        {
            var s = new Scene();
            DimModel d = T.Dim(s, P(0, 0), P(50, 0), 10, movable: false);
            T.Line(s, 25, 0, 25, 30);
            T.Solve(s);
            Assert.Same(d, s.Dims[0]);
        }

        private sealed class Liar : FakeApplier // AutoCAD 實際沒有按要求移動
        {
            public override DimModel Apply(DimModel o, Move m) { Applied++; return o; }
        }
        [Fact]
        public void Avoid_RejectsWhenRealGeometryStillOverlaps()
        {
            var s = new Scene();
            DimModel d = T.Dim(s, P(0, 0), P(100, 0), 10);
            T.Line(s, 48, 0, 48, 40);
            var ap = new Liar();
            AvoidResult r = T.Solve(s, null, ap);
            Assert.Equal(0, ap.Accepted);
            Assert.Equal(ap.Applied, ap.Rejected);
            Assert.InRange(ap.Applied, 1, 12);
            Assert.Equal(1, r.After);
            Assert.Same(d, s.Dims[0]);
        }

        [Fact]
        public void Avoid_AngularSlidesOnArc()
        {
            var s = new Scene();
            var d = new DimModel { Kind = DimKind.Angular, Movable = true, Target = true, TextHeight = 3.5, HasText = true, Radius = 50,
                Text = new Obb(P(52.5, 0), P(0, 1), 5, 1.75) };
            foreach (Seg g in Geo.FlattenArc(P(0, 0), 50, -0.7, 0.7)) d.Lines.Add(new DimSeg(g, LineKind.DimLine));
            s.Dims.Add(d);
            T.Line(s, 45, 0.5, 70, 0.5);
            Assert.Equal(0, T.Solve(s).After);
            Assert.Equal(52.5, s.Dims[0].Text.C.Length, 6);
        }

        [Theory]
        [InlineData(1)] [InlineData(20)]
        public void Avoid_RandomDense_InvariantsHold(double k)
        {
            for (int seed = 0; seed < 15; seed++)
            {
                Scene s = Dense(80, seed, k);
                DimModel[] before = s.Dims.ToArray();
                HashSet<Conflict> old = Detect(s).ToHashSet();
                var set = new LayoutSettings();
                AvoidResult r = T.Solve(s, set);
                Assert.True(r.After <= r.Before);
                Assert.All(r.Remaining, c => Assert.Contains(c, old)); // 不產生新的重疊
                for (int i = 0; i < before.Length; i++)
                {
                    Assert.Equal(before[i].P1, s.Dims[i].P1);
                    Assert.Equal(before[i].P2, s.Dims[i].P2);
                    Assert.True((s.Dims[i].Text.C - before[i].Text.C).Length <= set.MaxMove * k + 1e-6);
                }
            }
        }

        // ---------- 設定 ----------
        [Fact]
        public void Settings_RoundTripAndFallback()
        {
            string f = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xml");
            try
            {
                new LayoutSettings { TextGap = 2.5, ObstacleLayers = "*,~軸線", SmallStyle = "小字", NarrowText = true, UnifyStyle = false }.Save(f);
                LayoutSettings s = LayoutSettings.Load(f);
                Assert.True(s.NarrowText); Assert.False(s.UnifyStyle);
                Assert.Equal((2.5, "*,~軸線", "小字"), (s.TextGap, s.ObstacleLayers, s.SmallStyle));
                // 舊版檔案: 沒改過的舊預設值換成新值, 改過的保留
                string Old(string first) => $"<LayoutSettings><FirstRow>{first}</FirstRow><RowSpacing>8</RowSpacing></LayoutSettings>";
                File.WriteAllText(f, Old("10")); Assert.True(LayoutSettings.Load(f).UnifyStyle); Assert.Equal((6.0, 5.0), (LayoutSettings.Load(f).FirstRow, LayoutSettings.Load(f).RowSpacing));
                File.WriteAllText(f, Old("12")); Assert.Equal((12.0, 8.0), (LayoutSettings.Load(f).FirstRow, LayoutSettings.Load(f).RowSpacing));
                new LayoutSettings { FirstRow = 10, RowSpacing = 8 }.Save(f); Assert.Equal(10, LayoutSettings.Load(f).FirstRow);
                // 收窄文字: 新安裝、沒有這一項的舊檔案、1.3.1 寫入的關閉值都為開啟; 之後自己關閉的保留
                Assert.True(new LayoutSettings().NarrowText);
                File.WriteAllText(f, Old("6")); Assert.True(LayoutSettings.Load(f).NarrowText);
                File.WriteAllText(f, "<LayoutSettings><Version>2</Version><TextGap>2</TextGap><NarrowText>false</NarrowText></LayoutSettings>");
                Assert.True(LayoutSettings.Load(f).NarrowText); Assert.Equal(2.0, LayoutSettings.Load(f).TextGap);
                new LayoutSettings { NarrowText = false }.Save(f); Assert.False(LayoutSettings.Load(f).NarrowText);
                File.WriteAllText(f, "壞檔案");
                Assert.Equal(1.0, LayoutSettings.Load(f).TextGap);
            }
            finally { File.Delete(f); }
        }

        [Theory]
        [InlineData("*", "任意", true)] [InlineData("*,~DEFPOINTS", "Defpoints", false)] [InlineData("零件*,孔?", "零件-1", true)]
        [InlineData("零件*,孔?", "孔12", false)] [InlineData("~軸線", "零件", true)] [InlineData("A.B", "AxB", false)]
        public void Settings_LayerMatch(string pat, string layer, bool ok) =>
            Assert.Equal(ok, new LayoutSettings { ObstacleLayers = pat }.LayerMatches(layer));

        [Theory]
        [InlineData("auto", "zh-TW", "zh-Hant")] [InlineData("auto", "zh-Hant-HK", "zh-Hant")] [InlineData("auto", "zh-CN", "zh-Hans")]
        [InlineData("auto", "en-US", "en")] [InlineData("zh-Hans", "en-US", "zh-Hans")] [InlineData("en", "zh-TW", "en")] [InlineData("??", "de-DE", "en")]
        public void Language_Resolve(string setting, string culture, string want) => Assert.Equal(want, Lang.Resolve(setting, culture));

        // ---------- 圖面改動後自動重排 ----------
        [Fact]
        public void ChangeScope_OnlyNearbyDims()
        {
            var s = new Scene(); var set = new LayoutSettings();
            T.Dim(s, P(0, 0), P(50, 0), 10);
            T.Dim(s, P(0, 0), P(100, 0), 20);       // 與第一個同組
            T.Dim(s, P(1000, 0), P(1050, 0), 10);   // 另一個視圖
            var moved = new[] { new Box(10, -5, 20, 11) };
            Assert.Equal(new[] { 0, 1 }, ChangeScope.Affected(s.Dims, new int[0], new[] { new Box(40, -1, 60, 0) }, false, set).OrderBy(x => x));
            var far = new[] { new Box(49, 12, 51, 13) };   // 只在兩個標註的範圍之內
            Assert.DoesNotContain(2, ChangeScope.Affected(s.Dims, new int[0], moved, true, set));
            Assert.Empty(ChangeScope.Affected(s.Dims, new int[0], new[] { new Box(500, 0, 510, 10) }, true, set));
            Assert.Equal(new[] { 1 }, ChangeScope.Affected(s.Dims, new[] { 1 }, new Box[0], false, set));
            Assert.Equal(new[] { 0, 1 }, ChangeScope.Affected(s.Dims, new[] { 1 }, new Box[0], true, set).OrderBy(x => x));
            Assert.True(ChangeScope.Region(s.Dims, new[] { 0 }, set).Intersects(far[0]));
            Assert.False(ChangeScope.Region(s.Dims, new[] { 0 }, set).Intersects(new Box(900, 0, 901, 1)));
        }

        // ---------- 效能 ----------
        /// <summary>多個零件, 每個上方有密集連續標註(部分文字放不下)、總尺寸和斜向標註。</summary>
        private static Scene Dense(int count, int seed, double k)
        {
            var rnd = new Random(seed);
            var s = new Scene();
            for (int part = 0; s.Dims.Count < count; part++)
            {
                double ox = part % 10 * 500 * k, oy = part / 10 * 300 * k, x = 0;
                double ang = part % 3 == 2 ? 0.5 : 0;
                V2 R(double a, double b) => P(ox, oy) + P(a * k, b * k).Rotate(ang);
                while (x < 300 && s.Dims.Count < count - 1)
                {
                    double w = 5 + rnd.NextDouble() * 35;
                    T.Dim(s, R(x, 0), R(x + w, 0), 10 * k, 9 * k, 3.5 * k, k);
                    V2 a = R(x, -40), b = R(x, rnd.NextDouble() < 0.2 ? 14 : 0);
                    T.Line(s, a.X, a.Y, b.X, b.Y);
                    x += w;
                }
                T.Dim(s, R(0, 0), R(x, 0), 14 * k, 9 * k, 3.5 * k, k);
                V2 p = R(0, 0), q = R(x, 0);
                T.Line(s, p.X, p.Y, q.X, q.Y);
            }
            return s;
        }

        [Fact]
        public void Performance_1000Dims()
        {
            Scene s = Dense(1000, 1, 1);
            var rnd = new Random(2);
            for (int i = 0; i < 50000; i++)
            {
                double x = rnd.NextDouble() * 5000, y = rnd.NextDouble() * 1200 - 300;
                if ((y + 45) % 300 > 45 && (y + 45) % 300 < 90) continue;
                T.Line(s, x, y, x + rnd.NextDouble() * 20, y + rnd.NextDouble() * 20);
            }
            var w = Stopwatch.StartNew();
            int n = Detect(s).Count;
            long t1 = w.ElapsedMilliseconds; w.Restart();
            AvoidResult r = T.Solve(s);
            long t2 = w.ElapsedMilliseconds;
            _out.WriteLine($"標註 {s.Dims.Count}, 障礙 {s.Obstacles.Count}; 偵測 {n} 處 {t1} ms; 避讓 {r.Before}->{r.After}, {r.Iterations} 輪 {t2} ms; "
                + string.Join(", ", r.Used.Select(u => $"{u.Key}={u.Value}")));
            Assert.True(t1 + t2 < 20000);
        }
    }
}
