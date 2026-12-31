using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>標註可能移動到的範圍, 用來決定先讀取哪些圖形。</summary>
    public static class ChangeScope
    {
        public static Box BoxOf(DimModel d)
        {
            Box b = d.HasText ? d.Text.Box : new Box(d.LinePt.X, d.LinePt.Y, d.LinePt.X, d.LinePt.Y);
            foreach (DimSeg s in d.Lines) b = b.Union(s.Seg.Box);
            // 尺寸界線與圖形之間留有空隙, 因此線性標註要包含測量點
            return d.Kind == DimKind.Linear ? b.Union(new Box(d.P1.X, d.P1.Y, d.P2.X, d.P2.Y)) : b;
        }

        /// <summary>受影響的標註在允許移動範圍內可能碰到的區域。</summary>
        public static Box Region(IReadOnlyList<DimModel> dims, IEnumerable<int> affected, LayoutSettings s)
        {
            Box? r = null;
            foreach (int i in affected)
            {
                // 整理可能先移動標註線, 因此在最大移動距離之外再留出首排和數排的餘量
                double pad = (s.MaxMove + s.FirstRow + 4 * s.RowSpacing) * dims[i].Scale;
                Box b = BoxOf(dims[i]).Inflate(pad);
                r = r?.Union(b) ?? b;
            }
            return r ?? new Box(0, 0, 0, 0);
        }
    }
}
