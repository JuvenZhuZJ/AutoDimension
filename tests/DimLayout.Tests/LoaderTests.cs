using System;
using System.Collections.Generic;
using System.Linq;
using DimLayout.Core;
using Xunit;
using Xunit.Abstractions;

namespace DimLayout.Tests
{
    /// <summary>按需讀取: 結果必須與一次讀完整個空間完全相同, 而且只讀附近的圖元。圖面為虛構, 尺寸隨機。</summary>
    public class LoaderTests
    {
        private readonly ITestOutputHelper _out;
        public LoaderTests(ITestOutputHelper o) => _out = o;

        /// <summary>一個空間中的多個圖框, 每個有圖框線、零件、孔、文字和密集標註; 只選中其中一部分圖框。</summary>
        private static Scene Frames(int frames, Func<int, bool> selected, int seed)
        {
            var r = new Random(seed); var s = new Scene();
            for (int f = 0; f < frames; f++)
            {
                double ox = f % 5 * 330, oy = f / 5 * 160; bool on = selected(f);
                V2 A(double x, double y) => new V2(ox + x, oy + y);
                void Line(double a, double b, double c, double d) => T.Line(s, ox + a, oy + b, ox + c, oy + d);
                Line(0, 0, 320, 0); Line(320, 0, 320, 150); Line(320, 150, 0, 150); Line(0, 150, 0, 0);
                Line(40, 40, 280, 40); Line(280, 40, 280, 100); Line(280, 100, 40, 100); Line(40, 100, 40, 40);
                for (double x = 40; x < 279;)
                {
                    double w = Math.Min(280 - x, 6 + r.NextDouble() * 40);
                    T.Dim(s, A(x, 100), A(x + w, 100), 6 + r.Next(2) * 3, 8 + r.NextDouble() * 8, movable: on, target: on);
                    x += w;
                }
                T.Dim(s, A(40, 100), A(280, 100), 11, 14, movable: on, target: on);
                for (double y = 40; y < 99;) { double w = Math.Min(100 - y, 8 + r.NextDouble() * 25); T.Dim(s, A(40, y), A(40, y + w), 6, movable: on, target: on); y += w; }
                for (int k = 0; k < 30; k++) { double x = 40 + r.NextDouble() * 235, y = 40 + r.NextDouble() * 55; Line(x, y, x + 5, y + 5); }
                for (int k = 0; k < 5; k++)
                {
                    var o = new Obstacle { Label = "T", IsAnnotation = true };
                    o.Texts.Add(new Obb(A(40 + r.NextDouble() * 240, 104 + r.NextDouble() * 20), new V2(1, 0), 8, 1.75));
                    s.Obstacles.Add(o);
                }
            }
            return s;
        }

        /// <summary>把場景改成佔位, 返回按需讀取的引擎。region 為 null 時不預先讀取任何範圍。</summary>
        private static (OverlapEngine e, SceneLoader l) Lazy(Scene full, Box? region)
        {
            var s = new Scene();
            var l = new SceneLoader(i => full.Dims[i], i => { s.Obstacles[i].Segs = full.Obstacles[i].Segs; s.Obstacles[i].Texts = full.Obstacles[i].Texts; s.Obstacles[i].IsAnnotation = full.Obstacles[i].IsAnnotation; });
            foreach (DimModel d in full.Dims)
            {
                if (d.Target) { s.Dims.Add(d); continue; }
                s.Dims.Add(new DimModel { Index = d.Index, Kind = DimKind.Other });
                l.Add(d.Index, true, ChangeScope.BoxOf(d));
            }
            for (int i = 0; i < full.Obstacles.Count; i++)
            {
                Obstacle o = full.Obstacles[i];
                s.Obstacles.Add(new Obstacle());
                l.Add(i, false, o.Segs.Select(x => x.Box).Concat(o.Texts.Select(x => x.Box.Box)).Aggregate((a, b) => a.Union(b)));
            }
            var e = new OverlapEngine(s, l);
            if (region != null) e.Load(region.Value);
            return (e, l);
        }

        private static string Run(OverlapEngine e, LayoutSettings set)
        {
            var ap = new FakeApplier();
            List<Conflict> before = e.DetectAll();
            ArrangePlanner.Execute(ArrangePlanner.Plan(e.Scene.Dims.Where(d => d.Movable), e, set), e, ap);
            AvoidResult r = AvoidSolver.RunAll(e, set, ap);
            string C(IEnumerable<Conflict> c) => string.Join(" ", c.Select(x => $"{x.Kind}{x.A},{x.B}"));
            return C(before) + "|" + C(r.Remaining) + "|" + ap.Applied + "|"
                + string.Join(";", e.Scene.Dims.Where(d => d.Target).Select(d => $"{d.LinePt.X:R},{d.LinePt.Y:R},{d.Text.C.X:R},{d.Text.C.Y:R}"));
        }

        [Fact]
        public void OnDemand_SameResultAsReadingEverything()
        {
            var set = new LayoutSettings(); int conflicts = 0;
            for (int seed = 0; seed < 8; seed++)
            {
                // 選一個圖框、相鄰兩個、相距很遠的兩個、全部
                foreach (Func<int, bool> pick in new Func<int, bool>[] { f => f == 7, f => f == 7 || f == 8, f => f == 0 || f == 14, f => true })
                {
                    string want = Run(new OverlapEngine(Frames(15, pick, seed)), set);
                    conflicts += want.Split('|')[0].Split(' ').Length;
                    Scene full = Frames(15, pick, seed);
                    Box near = ChangeScope.Region(full.Dims, full.Dims.Where(d => d.Target).Select(d => d.Index), set);
                    Assert.Equal(want, Run(Lazy(full, near).e, set));
                    Assert.Equal(want, Run(Lazy(Frames(15, pick, seed), null).e, set));    // 初始範圍只影響速度
                }
            }
            Assert.True(conflicts > 500);
        }

        [Fact]
        public void OnDemand_ReadsOnlyNearby()
        {
            Scene full = Frames(40, f => f == 7, 1); var set = new LayoutSettings();
            var (e, l) = Lazy(full, ChangeScope.Region(full.Dims, full.Dims.Where(d => d.Target).Select(d => d.Index), set));
            Run(e, set);
            _out.WriteLine($"讀取 {l.Loaded} / {l.Total}");
            Assert.InRange(l.Loaded, 40, l.Total / 3);
        }

        [Fact]
        public void OnDemand_UnselectedNeighbourIsObstacle()
        {
            // 沒有選中的標註在初始範圍之外, 仍然必須被偵測到
            var full = new Scene();
            T.Dim(full, new V2(0, 0), new V2(40, 0), 10);
            T.Dim(full, new V2(5, 0), new V2(35, 0), 10, movable: false, target: false);
            var (e, l) = Lazy(full, new Box(1000, 1000, 1001, 1001));
            Assert.Equal(0, l.Loaded);
            Assert.Contains(e.DetectAll(), c => c.Kind == ConflictKind.TextText);
            Assert.Equal(1, l.Loaded);
        }
    }
}
