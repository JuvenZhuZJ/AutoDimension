using System;
using System.Diagnostics;

namespace DimLayout.Cad
{
    /// <summary>命令各部分的耗時。命令不會同時執行, 所以用靜態計時器即可。</summary>
    internal static class Perf
    {
        /// <summary>可巢狀的計時器: 只在最外層開始和停止。</summary>
        internal sealed class Clock
        {
            private readonly Stopwatch _w = new Stopwatch();
            private int _depth;
            public double Seconds => _w.Elapsed.TotalSeconds;
            public void Reset() { _w.Reset(); _depth = 0; }
            public Scope Time() { if (_depth++ == 0) _w.Start(); return new Scope(this); }
            private void Leave() { if (--_depth == 0) _w.Stop(); }
            public readonly struct Scope : IDisposable
            {
                private readonly Clock _c;
                public Scope(Clock c) => _c = c;
                public void Dispose() => _c.Leave();
            }
        }

        /// <summary>Read: 讀取圖面; Redraw: AutoCAD 修改並重新生成標註; Wait: 等待使用者回答。</summary>
        public static readonly Clock Total = new Clock(), Read = new Clock(), Redraw = new Clock(), Wait = new Clock();
        public static void Reset() { Total.Reset(); Read.Reset(); Redraw.Reset(); Wait.Reset(); }
    }
}
