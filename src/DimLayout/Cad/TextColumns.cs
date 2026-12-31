using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>
    /// 讀取多行文字中各段字元的實際範圍(見 TextShape)。
    /// 在記憶體中分解出各段文字和分數線, 不寫入圖面。內容和大小相同的文字只分解一次。
    /// </summary>
    internal sealed class TextColumns
    {
        private readonly Dictionary<object, Box[]> _cache = new Dictionary<object, Box[]>();

        /// <summary>返回 null 表示使用整個文字框。</summary>
        public Box[] Of(MText t, Obb box)
        {
            try
            {
                string s = t.Contents ?? "";
                // 沒有格式碼和換行時只有一段。\A 只是整段的垂直對齊, 標註文字開頭都有
                string body = s.Length > 4 && s.StartsWith("\\A", System.StringComparison.Ordinal) && s[3] == ';' ? s.Substring(4) : s;
                if (body.IndexOf('\\') < 0 && body.IndexOf('\n') < 0) return null;
                object key = (s, t.TextStyleId, t.TextHeight, t.ActualWidth, t.ActualHeight, t.Attachment, t.Normal.Z < 0);
                if (_cache.TryGetValue(key, out Box[] r)) return r;
                return _cache[key] = TextShape.Columns(box, Pieces(t));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }     // 無法分解: 與以前一樣使用整個框
        }

        private static List<Obb> Pieces(MText t)
        {
            var res = new List<Obb>();
            using (var parts = new DBObjectCollection())
            {
                t.Explode(parts);
                foreach (DBObject o in parts)
                    using (o)
                    {
                        if (o is DBText d) { if (GeometryReader.TryDBText(d, out Obb b)) res.Add(b); }
                        else if (o is Line l && l.Length > 1e-9)       // 分數線、底線
                        {
                            V2 a = GeometryReader.To2(l.StartPoint), e = GeometryReader.To2(l.EndPoint);
                            res.Add(new Obb((a + e) * 0.5, e - a, (e - a).Length / 2, 0));
                        }
                    }
            }
            return res;
        }
    }
}
