using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>自動重排的方式: 關閉 / 只避讓 / 整理加避讓。</summary>
    public enum AutoLayoutMode { Off, Avoid, Full }

    /// <summary>圖面改動後, 求需要重排的標註和需要讀取障礙物的範圍, 避免每次處理整張圖。</summary>
    public static class ChangeScope
    {
        public static Box BoxOf(DimModel d)
        {
            Box b = d.HasText ? d.Text.Box : new Box(d.LinePt.X, d.LinePt.Y, d.LinePt.X, d.LinePt.Y);
            foreach (DimSeg s in d.Lines) b = b.Union(s.Seg.Box);
            // 尺寸界線與圖形之間留有空隙, 因此線性標註要包含測量點
            return d.Kind == DimKind.Linear ? b.Union(new Box(d.P1.X, d.P1.Y, d.P2.X, d.P2.Y)) : b;
        }

        /// <param name="touched">本次被修改或新增的標註。</param>
        /// <param name="changed">本次被修改或新增的圖形範圍。</param>
        /// <param name="wholeClusters">整理時必須包含同組的全部標註, 否則無法正確分排。</param>
        public static HashSet<int> Affected(IReadOnlyList<DimModel> dims, ICollection<int> touched, IReadOnlyList<Box> changed,
                                            bool wholeClusters, LayoutSettings s)
        {
            var hit = new HashSet<int>(touched);
            foreach (DimModel d in dims)
            {
                if (hit.Contains(d.Index)) continue;
                Box b = BoxOf(d).Inflate(s.TextGap * d.Scale);
                for (int i = 0; i < changed.Count; i++)
                    if (b.Intersects(changed[i])) { hit.Add(d.Index); break; }
            }
            if (wholeClusters && hit.Count > 0)
                foreach (List<DimModel> c in ArrangePlanner.AllClusters(dims.Where(d => d.Movable), s))
                    if (c.Any(d => hit.Contains(d.Index))) hit.UnionWith(c.Select(d => d.Index));
            return hit;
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
