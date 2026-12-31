using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;

namespace DimLayout.Commands
{
    /// <summary>文字過大時, 詢問後把整張圖面的標註都換成使用者在 DLSET 中指定的較小標註樣式, 使一張圖面只有一個樣式。</summary>
    internal static class SmallStyle
    {
        /// <summary>有標註被切換時重新讀取場景, 呼叫者必須在此之後才建立 DimEditor。</summary>
        public static void Offer(Session s)
        {
            List<int> big = TextFit.TooBig(s.Scene.Movable);
            string name = s.Set.SmallStyle, found = Lang.T($"有 {big.Count} 個標註的文字比可用空間大。", $"有 {big.Count} 个标注的文字比可用空间大。", $"The text of {big.Count} dimension(s) is too big for its space.");
            if (string.IsNullOrEmpty(name))
            {
                if (big.Count == 0) return;
                s.Print(found + Lang.T("可在 DLSET 中選擇一個較小的標註樣式供切換; 這次保持原大小。", "可在 DLSET 中选择一个较小的标注样式供切换; 这次保持原大小。", " You can choose a smaller dimension style for this in DLSET. Sizes left as they are."));
                return;
            }
            var table = (DimStyleTable)s.Tr.GetObject(s.Db.DimStyleTableId, OpenMode.ForRead);
            if (!table.Has(name))
            {
                if (big.Count == 0) return;
                s.Print(found + Lang.T($"此圖面沒有標註樣式「{name}」, 保持原大小。", $"此图纸没有标注样式“{name}”, 保持原大小。", $" This drawing has no dimension style named \"{name}\". Sizes left as they are."));
                return;
            }
            ObjectId style = table[name];
            bool Other(ObjectId id) => ((Dimension)s.Tr.GetObject(id, OpenMode.ForRead)).DimensionStyle != style;
            big.RemoveAll(i => !Other(s.Scene.Ids[i]));

            // 整張圖面(模型空間和所有配置)的標註, 包括沒有選中的
            var rest = new List<ObjectId>(); int small = 0, inBlocks = 0;
            foreach (ObjectId bid in (BlockTable)s.Tr.GetObject(s.Db.BlockTableId, OpenMode.ForRead))
            {
                var btr = (BlockTableRecord)s.Tr.GetObject(bid, OpenMode.ForRead);
                if (btr.IsFromExternalReference || btr.IsDependent || (btr.IsAnonymous && !btr.IsLayout)) continue;
                foreach (ObjectId id in btr)
                {
                    s.Tick();
                    if (!id.ObjectClass.IsDerivedFrom(DimClass)) continue;
                    if (!Other(id)) { if (btr.IsLayout) small++; }
                    else if (btr.IsLayout) rest.Add(id);
                    else inBlocks++;
                }
            }
            SwitchReason why = TextFit.Reason(big.Count, small, rest.Count);
            if (why == SwitchReason.None) return;

            string ask = (why == SwitchReason.TooBig
                    ? Lang.T($"有 {big.Count} 個標註的文字比可用空間大。", $"有 {big.Count} 个标注的文字比可用空间大。", $"The text of {big.Count} dimension(s) is too big for its space.")
                    : Lang.T($"此圖面有 {small} 個標註使用樣式「{name}」, 另有 {rest.Count} 個使用其他樣式。", $"此图纸有 {small} 个标注使用样式“{name}”, 另有 {rest.Count} 个使用其他样式。", $"{small} dimension(s) in this drawing use the style \"{name}\" and {rest.Count} use another style."))
                + Lang.T($"\n要把整張圖面的標註都換成「{name}」嗎? 共 {rest.Count} 個, 包括沒有選中的和其他配置中的。\n\n選「否」會按目前大小排版。",
                    $"\n要把整张图纸的标注都换成“{name}”吗? 共 {rest.Count} 个, 包括没有选中的和其他布局中的。\n\n选“否”会按当前大小排版。",
                    $"\nSwitch every dimension in the drawing to \"{name}\"? That changes {rest.Count} dimension(s), including ones you didn't select and ones on other layouts.\n\nChoose No to keep the current sizes.");
            DialogResult a = MessageBox.Show(ask, "DimLayout", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (a == DialogResult.Cancel) throw new OperationCanceledException();
            if (a != DialogResult.Yes) { s.Print(Lang.T("未更換標註樣式。", "未更换标注样式。", "Dimension style not changed.")); return; }

            SortedDictionary<string, int> failed = DimEditor.SwitchAll(s, rest, big, style);
            if (failed.Count > 0)
            {
                string list = string.Join("\n", failed.Select(f => $"- {f.Value}: {f.Key}"));
                string msg = Lang.T($"沒有更換任何標註, 以免圖面出現兩種樣式。不能換成「{name}」的標註:\n{list}\n\n解決後再執行一次。現在按目前大小排版。",
                    $"没有更换任何标注, 以免图纸出现两种样式。不能换成“{name}”的标注:\n{list}\n\n解决后再执行一次。现在按当前大小排版。",
                    $"No dimensions were switched, so that the drawing doesn't end up with two styles. These can't change to \"{name}\":\n{list}\n\nFix this and run the command again. The layout continues at the current sizes.");
                s.Print(msg);
                MessageBox.Show(msg, "DimLayout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            s.CurrentStyle = style;     // 之後新畫的標註也用同一樣式
            s.Print(Lang.T($"已把 {rest.Count} 個標註換成樣式「{name}」, 並設為目前標註樣式。", $"已把 {rest.Count} 个标注换成样式“{name}”, 并设为当前标注样式。", $"{rest.Count} dimension(s) switched to style \"{name}\", which is now the current dimension style."));
            if (inBlocks > 0) s.Print(Lang.T($"  圖塊定義內另有 {inBlocks} 個標註使用其他樣式, 沒有更換。", $"  图块定义内另有 {inBlocks} 个标注使用其他样式, 没有更换。", $"  {inBlocks} dimension(s) inside block definitions use another style and were not changed."));
            s.Scene = CadScene.Build(s.Tr, s.Db, s.Selection, s.Set, s.Tick);
        }

        private static readonly RXClass DimClass = RXObject.GetClass(typeof(Dimension));
    }
}
