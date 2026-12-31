using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Cad;
using DimLayout.Core;

namespace DimLayout.Commands
{
    /// <summary>
    /// 文字放不下時, 把選中的標註文字收窄到同一字寬。做法是複製文字樣式並改小寬度因子, 再作為各標註的替代值;
    /// 不寫入標註的文字內容, 所以數值仍隨圖形更新。沒有選中的標註不變。設定關閉或圖面改動後放得下時, 下次選中它們執行會恢復原字寬。
    /// </summary>
    internal static class NarrowText
    {
        /// <summary>返回 true 表示字寬有變化, 呼叫者需要重新讀取場景。</summary>
        /// <param name="fresh">已讀取且之後沒有修改過的場景, 可直接取用, 不必再讀。</param>
        /// <param name="quiet">試算時不輸出訊息。</param>
        public static bool Apply(Session s, bool lockedToo = false, bool quiet = false, CadScene fresh = null)
        {
            var dims = new List<(ObjectId id, string style, int now)>(); var models = new List<(DimModel, int)>();
            var layers = new Dictionary<ObjectId, bool>(); var reader = new DimReader(s.Db, s.Set);
            int locked = 0;
            foreach (ObjectId id in CadScene.SelectedDims(s.Tr, s.Db, s.Selection, s.Tick))
            {
                var d = (Dimension)s.Tr.GetObject(id, OpenMode.ForRead);
                if (!layers.TryGetValue(d.LayerId, out bool isLocked))
                    layers[d.LayerId] = isLocked = ((LayerTableRecord)s.Tr.GetObject(d.LayerId, OpenMode.ForRead)).IsLocked;
                string name = ((TextStyleTableRecord)s.Tr.GetObject(d.TextStyleId, OpenMode.ForRead)).Name;
                TextFit.BaseStyle(name, out int now);
                if (isLocked && !lockedToo) { locked++; continue; }
                dims.Add((id, name, now));
                if (!s.Set.NarrowText) continue;
                try { DimModel m = fresh != null ? fresh.ModelOf(id) : reader.Read(s.Tr, d, 0); if (m != null) models.Add((m, now)); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            int width = s.Set.NarrowText ? TextFit.CommonWidth(models) : 100;

            int n = 0, failed = 0;
            var styles = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, name, now) in dims)
            {
                if (now == width) continue;
                s.Tick();
                if (!styles.TryGetValue(name, out ObjectId target)) styles[name] = target = Style(s, name, width);
                if (!target.IsNull && DimEditor.SetTextStyle(s, id, target)) n++; else failed++;
            }
            if (quiet) return n > 0;
            if (n > 0)
                s.Print(width == 100 ? Lang.T($"{n} 個標註的文字恢復原字寬。", $"{n} 个标注的文字恢复原字宽。", $"Text of {n} dimension(s) restored to full width.")
                    : Lang.T($"選中的 {n} 個標註的文字收窄到 {width}%。", $"选中的 {n} 个标注的文字收窄到 {width}%。", $"Text of {n} selected dimension(s) narrowed to {width}% width."));
            if (failed > 0) s.Print(Lang.T($"  {failed} 個標註無法改變字寬, 保持原樣。", $"  {failed} 个标注无法改变字宽, 保持原样。", $"  {failed} dimension(s) could not be changed and kept their width."));
            if (locked > 0 && n > 0) s.Print(Lang.T($"  鎖定圖層上的 {locked} 個標註沒有改變字寬。", $"  锁定图层上的 {locked} 个标注没有改变字宽。", $"  {locked} dimension(s) on locked layers were not changed."));
            return n > 0;
        }

        /// <summary>取得(必要時建立)指定字寬的文字樣式。原樣式已不存在時返回 Null。</summary>
        private static ObjectId Style(Session s, string name, int width)
        {
            var table = (TextStyleTable)s.Tr.GetObject(s.Db.TextStyleTableId, OpenMode.ForRead);
            string from = TextFit.BaseStyle(name, out _), to = TextFit.StyleName(name, width);
            if (!table.Has(from)) return ObjectId.Null;
            if (width == 100) return table[from];
            var src = (TextStyleTableRecord)s.Tr.GetObject(table[from], OpenMode.ForRead);
            TextStyleTableRecord rec;
            if (table.Has(to)) rec = (TextStyleTableRecord)s.Tr.GetObject(table[to], OpenMode.ForWrite);
            else
            {
                rec = new TextStyleTableRecord { Name = to };
                table.UpgradeOpen();
                table.Add(rec);
                s.Tr.AddNewlyCreatedDBObject(rec, true);
            }
            // 每次都與原樣式同步, 原樣式改了字型也會跟著改
            rec.FileName = src.FileName; rec.BigFontFileName = src.BigFontFileName;
            if (!string.IsNullOrEmpty(src.Font.TypeFace)) rec.Font = src.Font;
            rec.ObliquingAngle = src.ObliquingAngle; rec.TextSize = src.TextSize; rec.IsVertical = src.IsVertical; rec.FlagBits = src.FlagBits;
            rec.XScale = src.XScale * width / 100;
            return rec.ObjectId;
        }
    }
}
