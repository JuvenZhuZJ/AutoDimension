using System;
using System.Collections.Generic;
using System.Linq;

namespace DimLayout.Core
{
    /// <summary>
    /// 文字的實際輪廓。堆疊分數比旁邊的整數或直徑符號高, 整個文字框的角落因此是空白的, 那裡沒有字元。
    /// 輪廓由沿文字方向排列的若干直條組成, 每條的高度是該處字元的上下範圍。
    /// 字元之間的空隙仍算在內, 所以從兩個字元中間穿過的線照樣算重疊。
    /// </summary>
    public static class TextShape
    {
        /// <param name="box">整個文字框。</param>
        /// <param name="pieces">各段字元和分數線的框。</param>
        /// <returns>相對框中心、以文字方向為 X 軸的直條, 從左到右首尾相接; 沒有空白角落或資料不可信時返回 null, 即使用整個框。</returns>
        public static Box[] Columns(Obb box, IEnumerable<Obb> pieces)
        {
            var list = new List<Box>();
            double out_ = 0.5 * box.HH;     // 超出文字框太多, 說明各段與文字框對不上
            foreach (Obb o in pieces)
            {
                V2 c = o.C - box.C; double x = c.Dot(box.U), y = c.Dot(box.V), rx = o.Radius(box.U), ry = o.Radius(box.V);
                if (x - rx < -box.HW - out_ || x + rx > box.HW + out_ || y - ry < -box.HH - out_ || y + ry > box.HH + out_) return null;
                double x0 = Math.Max(x - rx, -box.HW), x1 = Math.Min(x + rx, box.HW), y0 = Math.Max(y - ry, -box.HH), y1 = Math.Min(y + ry, box.HH);
                if (x1 > x0 && y1 >= y0) list.Add(new Box(x0, y0, x1, y1));
            }
            if (list.Count < 2) return null;
            // 少讀了字元時寧可多報, 不可漏報
            if (list.Max(b => b.MaxX) - list.Min(b => b.MinX) < 1.6 * box.HW || list.Max(b => b.MaxY) - list.Min(b => b.MinY) < 1.2 * box.HH) return null;

            double[] cut = list.SelectMany(b => new[] { b.MinX, b.MaxX }).OrderBy(v => v).ToArray();
            double eps = 1e-6 * box.HW;
            var cols = new List<(double x0, double x1, double y0, double y1, bool gap)>();
            double at = cut[0];
            foreach (double x in cut)
            {
                if (x - at <= eps) continue;
                double mid = (at + x) / 2; var here = list.Where(b => b.MinX < mid && b.MaxX > mid).ToList();
                cols.Add(here.Count == 0 ? (at, x, 0, 0, true) : (at, x, here.Min(b => b.MinY), here.Max(b => b.MaxY), false));
                at = x;
            }
            var res = new List<Box>();
            for (int i = 0; i < cols.Count; i++)
            {
                var (x0, x1, y0, y1, gap) = cols[i];
                if (gap)
                {
                    // 空隙兩側必有字元。取兩側共有的高度: 從中間穿過的線必定經過這裡, 而較矮一側上方的空白不算
                    var l = cols[i - 1]; var r = cols[i + 1];
                    y0 = Math.Max(l.y0, r.y0); y1 = Math.Min(l.y1, r.y1);
                    if (y1 <= y0) { y0 = Math.Min(l.y0, r.y0); y1 = Math.Max(l.y1, r.y1); }
                }
                Box last = res.Count > 0 ? res[res.Count - 1] : default;
                if (res.Count > 0 && Math.Abs(last.MinY - y0) <= eps && Math.Abs(last.MaxY - y1) <= eps) res[res.Count - 1] = new Box(last.MinX, y0, x1, y1);
                else res.Add(new Box(x0, y0, x1, y1));
            }
            return res.Count < 2 ? null : res.ToArray();
        }

        /// <summary>
        /// 直條在圖面中的位置, 整個輪廓向內收縮 shrink。返回 null 表示使用整個框。
        /// 直條相接處不收縮並略微重疊, 否則恰好位於接縫的線會漏掉。
        /// </summary>
        public static Obb[] Place(Obb box, Box[] cols, double shrink)
        {
            if (cols == null) return null;
            double lo = cols[0].MinX + shrink, hi = cols[cols.Length - 1].MaxX - shrink, lap = 1e-3 * box.HH;
            var res = new List<Obb>(cols.Length);
            for (int i = 0; i < cols.Length; i++)
            {
                double x0 = Math.Max(lo, i > 0 ? cols[i].MinX - lap : lo), x1 = Math.Min(hi, i < cols.Length - 1 ? cols[i].MaxX + lap : hi);
                if (x1 <= x0) continue;
                double hh = Math.Max(1e-9, (cols[i].MaxY - cols[i].MinY) / 2 - shrink);
                res.Add(new Obb(box.C + box.U * ((x0 + x1) / 2) + box.V * ((cols[i].MinY + cols[i].MaxY) / 2), box.U, (x1 - x0) / 2, hh));
            }
            return res.Count == 0 ? null : res.ToArray();
        }
    }
}
