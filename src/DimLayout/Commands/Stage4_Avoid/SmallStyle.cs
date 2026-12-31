using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Cad;
using DimLayout.Core;

namespace DimLayout.Commands
{
    /// <summary>文字過大時, 詢問後把這些標註換成使用者在 DLSET 中指定的較小標註樣式。</summary>
    internal static class SmallStyle
    {
        /// <summary>有標註被切換時重新讀取場景, 呼叫者必須在此之後才建立 DimEditor。</summary>
        public static void Offer(Session s)
        {
            List<int> big = TextFit.TooBig(s.Scene.Movable);
            if (big.Count == 0) return;
            string name = s.Set.SmallStyle, found = Lang.T($"有 {big.Count} 個標註的文字比可用空間大。", $"有 {big.Count} 个标注的文字比可用空间大。", $"The text of {big.Count} dimension(s) is too big for its space.");
            if (string.IsNullOrEmpty(name))
            {
                s.Print(found + Lang.T("可在 DLSET 中選擇一個較小的標註樣式供切換; 這次保持原大小。", "可在 DLSET 中选择一个较小的标注样式供切换; 这次保持原大小。", " You can choose a smaller dimension style for this in DLSET. Sizes left as they are."));
                return;
            }
            var table = (DimStyleTable)s.Tr.GetObject(s.Db.DimStyleTableId, OpenMode.ForRead);
            if (!table.Has(name))
            {
                s.Print(found + Lang.T($"此圖面沒有標註樣式「{name}」, 保持原大小。", $"此图纸没有标注样式“{name}”, 保持原大小。", $" This drawing has no dimension style named \"{name}\". Sizes left as they are."));
                return;
            }
            ObjectId style = table[name];
            big.RemoveAll(i => ((Dimension)s.Tr.GetObject(s.Scene.Ids[i], OpenMode.ForRead)).DimensionStyle == style);
            if (big.Count == 0) return;     // 已經是較小的樣式, 不再詢問

            string ask = Lang.T($"有 {big.Count} 個標註的文字比可用空間大。\n要把這些標註換成標註樣式「{name}」嗎?\n\n選「否」會按目前大小排版。",
                $"有 {big.Count} 个标注的文字比可用空间大。\n要把这些标注换成标注样式“{name}”吗?\n\n选“否”会按当前大小排版。",
                $"The text of {big.Count} dimension(s) is too big for its space.\nSwitch those dimensions to the dimension style \"{name}\"?\n\nChoose No to lay them out at their current size.");
            DialogResult a = MessageBox.Show(ask, "DimLayout", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (a == DialogResult.Cancel) throw new OperationCanceledException();
            if (a != DialogResult.Yes) { s.Print(Lang.T("未更換標註樣式。", "未更换标注样式。", "Dimension style not changed.")); return; }

            var ed = new DimEditor(s.Db, s.Scene);
            var rec = (DimStyleTableRecord)s.Tr.GetObject(style, OpenMode.ForRead);
            int n = 0;
            foreach (int i in big) { s.Tick(); if (ed.SwitchStyle(i, style, rec)) n++; }
            s.Print(Lang.T($"已把 {n} 個標註換成樣式「{name}」。", $"已把 {n} 个标注换成样式“{name}”。", $"{n} dimension(s) switched to style \"{name}\"."));
            if (n < big.Count)
                s.Print(Lang.T($"  {big.Count - n} 個保持原樣式: {ed.LastError}", $"  {big.Count - n} 个保持原样式: {ed.LastError}", $"  {big.Count - n} kept their style: {ed.LastError}"));
            if (n > 0) s.Scene = CadScene.Build(s.Tr, s.Db, s.Selection, s.Set, s.Tick);
        }
    }
}
