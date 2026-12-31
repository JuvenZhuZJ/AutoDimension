using System;
using System.Collections.Generic;

namespace DimLayout.Core
{
    /// <summary>
    /// 按需讀取: 先只登記每個圖元的外框, 偵測查詢到某個範圍時才真正讀取其中的圖元。
    /// 每次查詢前都由 OverlapEngine 確認範圍已讀取, 所以不論標註移到哪裡, 結果都與一次讀完整個空間相同;
    /// 初始範圍只影響速度。登記的外框必須包含圖元的全部幾何, 可以偏大。
    /// </summary>
    public sealed class SceneLoader
    {
        public static readonly Box Everywhere = new Box(-1e300, -1e300, 1e300, 1e300);

        internal readonly struct Item
        {
            public readonly Box Box; public readonly int Index; public readonly bool IsDim;
            public Item(Box b, int i, bool dim) { Box = b; Index = i; IsDim = dim; }
        }

        private List<Item> _pending = new List<Item>();
        private Box? _loaded;
        /// <summary>讀取標註; 返回 null 表示無法讀取。</summary>
        internal readonly Func<int, DimModel> ReadDim;
        /// <summary>讀取障礙物並填入 Scene.Obstacles 中的同一項。</summary>
        internal readonly Action<int> ReadObstacle;

        public SceneLoader(Func<int, DimModel> readDim, Action<int> readObstacle) { ReadDim = readDim; ReadObstacle = readObstacle; }

        /// <summary>登記的圖元總數和其中已讀取的數量。</summary>
        public int Total { get; private set; }
        public int Loaded => Total - _pending.Count;

        public void Add(int index, bool isDim, Box box) { _pending.Add(new Item(box, index, isDim)); Total++; }

        internal bool Covers(in Box b) => _pending.Count == 0 || (_loaded is Box l && l.Contains(b));

        /// <summary>把已讀取範圍擴大到包含 b, 取出新範圍內尚未讀取的圖元。</summary>
        internal List<Item> Take(in Box b)
        {
            Box r = b;
            if (_loaded is Box l)
            {
                r = l.Union(b);
                r = r.Inflate(0.1 * Math.Max(r.MaxX - r.MinX, r.MaxY - r.MinY));    // 多讀一些, 避免逐步擴大
            }
            _loaded = r;
            var take = new List<Item>(); var rest = new List<Item>();
            foreach (Item it in _pending) (it.Box.Intersects(r) ? take : rest).Add(it);
            _pending = rest;
            return take;
        }
    }
}
