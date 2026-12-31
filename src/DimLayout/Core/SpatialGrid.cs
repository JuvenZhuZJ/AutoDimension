using System;
using System.Collections.Generic;

namespace DimLayout.Core
{
    /// <summary>索引中的一个图元: 线段或文字框。</summary>
    public sealed class GridItem
    {
        public int Owner;           // 所属标注或障碍物的下标
        public LineKind Kind;       // 仅标注线条使用
        public bool IsText;
        public Seg Seg;
        public Obb Obb;
        public Box Box;
        internal int Stamp;
        internal List<long> Cells;  // 仅可删除的图元记录所在格子
    }

    /// <summary>
    /// 均匀网格空间索引。线段只登记它真正穿过的格子, 所以图框等长斜线不会占满整个包围盒。
    /// 跨越格子太多的图元放入 _large, 每次查询都检查。
    /// </summary>
    public sealed class SpatialGrid
    {
        private const int MaxCells = 20000;
        private readonly double _cell;
        private readonly Dictionary<long, List<GridItem>> _cells = new Dictionary<long, List<GridItem>>();
        private readonly List<GridItem> _large = new List<GridItem>();
        private int _stamp;

        public SpatialGrid(double cellSize)
        {
            _cell = cellSize > 1e-9 && !double.IsInfinity(cellSize) ? cellSize : 1;
        }

        private double Idx(double v) => Math.Floor(v / _cell);
        private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
        private static bool Safe(double v) => Math.Abs(v) < 2e9; // 防止 int 溢出

        public GridItem AddSegment(int owner, Seg s, LineKind kind, bool removable)
        {
            var it = new GridItem { Owner = owner, Seg = s, Kind = kind, Box = s.Box };
            return Add(it, removable);
        }
        public GridItem AddText(int owner, Obb o, bool removable)
        {
            var it = new GridItem { Owner = owner, Obb = o, IsText = true, Box = o.Box };
            return Add(it, removable);
        }

        private GridItem Add(GridItem it, bool removable)
        {
            if (removable) it.Cells = new List<long>();
            Box b = it.Box;
            double x0 = Idx(b.MinX), x1 = Idx(b.MaxX), y0 = Idx(b.MinY), y1 = Idx(b.MaxY);
            bool safe = Safe(x0) && Safe(x1) && Safe(y0) && Safe(y1);
            // 线段穿过的格子数约为 dx+dy; 矩形为 dx*dy
            double cost = it.IsText ? (x1 - x0 + 1) * (y1 - y0 + 1) : (x1 - x0) + (y1 - y0) + 1;
            if (!safe || cost > MaxCells) { _large.Add(it); return it; }

            for (int x = (int)x0; x <= (int)x1; x++)
            {
                double lo = b.MinY, hi = b.MaxY;
                double dx = it.Seg.B.X - it.Seg.A.X;
                if (!it.IsText && x1 > x0 && Math.Abs(dx) > 1e-12)
                {
                    // 求线段在本列 [x*cell,(x+1)*cell] 内的 y 范围
                    double ta = (x * _cell - it.Seg.A.X) / dx, tb = ((x + 1) * _cell - it.Seg.A.X) / dx;
                    double t0 = Math.Max(0, Math.Min(ta, tb)), t1 = Math.Min(1, Math.Max(ta, tb));
                    double dy = it.Seg.B.Y - it.Seg.A.Y;
                    double ya = it.Seg.A.Y + dy * t0, yb = it.Seg.A.Y + dy * t1;
                    double pad = _cell * 1e-6;
                    lo = Math.Min(ya, yb) - pad; hi = Math.Max(ya, yb) + pad;
                }
                for (int y = (int)Idx(lo); y <= (int)Idx(hi); y++)
                {
                    long k = Key(x, y);
                    if (!_cells.TryGetValue(k, out var list)) _cells[k] = list = new List<GridItem>(4);
                    list.Add(it);
                    it.Cells?.Add(k);
                }
            }
            return it;
        }

        public void Remove(GridItem it)
        {
            if (it.Cells == null || it.Cells.Count == 0) { _large.Remove(it); return; }
            foreach (long k in it.Cells)
                if (_cells.TryGetValue(k, out var list)) list.Remove(it);
        }

        /// <summary>返回包围盒与 box 相交的图元(已去重)。result 会先被清空。</summary>
        public void Query(in Box box, List<GridItem> result)
        {
            result.Clear();
            _stamp++;
            foreach (GridItem it in _large)
                if (it.Box.Intersects(box)) result.Add(it);
            double x0 = Idx(box.MinX), x1 = Idx(box.MaxX), y0 = Idx(box.MinY), y1 = Idx(box.MaxY);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) > _cells.Count)
            {
                // 查询范围比已用格子还多, 直接遍历已用格子
                foreach (var list in _cells.Values) Collect(list, box, result);
                return;
            }
            if (!(Safe(x0) && Safe(x1) && Safe(y0) && Safe(y1))) return;
            for (int x = (int)x0; x <= (int)x1; x++)
                for (int y = (int)y0; y <= (int)y1; y++)
                    if (_cells.TryGetValue(Key(x, y), out var list)) Collect(list, box, result);
        }
        private void Collect(List<GridItem> list, in Box box, List<GridItem> result)
        {
            for (int i = 0; i < list.Count; i++)
            {
                GridItem it = list[i];
                if (it.Stamp == _stamp) continue;
                it.Stamp = _stamp;
                if (it.Box.Intersects(box)) result.Add(it);
            }
        }
    }
}
