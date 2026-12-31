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
    /// <summary>
    /// 建議更換選中標註的樣式, 使它們只有一個樣式; 沒有選中的標註不變, 目前標註樣式也不變。修改前一定先詢問, 而且一次執行最多詢問一次:
    /// - 選中的標註混用多個樣式(且設定允許): 先試較大的樣式, 文字放不下才改用 DLSET 中指定的較小樣式;
    /// - 其他情況: 只在文字過大時建議較小樣式。
    /// </summary>
    internal static class SmallStyle
    {
        /// <summary>
        /// 返回 true 表示已切換: 此時 s.Scene 已重新讀取, 仍只處理選中的標註(包括鎖定圖層上的),
        /// 呼叫者應接著用 Respace 排目前空間。必須在此之後才建立 DimEditor。
        /// </summary>
        public static bool Offer(Session s)
        {
            List<ObjectId> all = CadScene.SelectedDims(s.Tr, s.Db, s.Selection, s.Tick);
            bool asked = false;
            if (s.Set.UnifyStyle && all.Select(id => StyleOf(s, id)).Distinct().Count() > 1 && Unify(s, all, out asked)) return true;

            // 先試略微收窄文字(若已開啟), 仍放不下才建議換樣式
            if (NarrowText.Apply(s)) s.Scene = CadScene.Build(s.Tr, s.Db, s.Selection, s.Set, s.Tick);
            return !asked && OfferSmaller(s, all);
        }

        // ---------------- 混用樣式 ----------------
        /// <param name="done">已經詢問過, 或已確定兩種樣式都不能用: 本次不再詢問。</param>
        private static bool Unify(Session s, List<ObjectId> all, out bool done)
        {
            done = false;
            var reader = new DimReader(s.Db, s.Set);
            var heights = new Dictionary<ObjectId, List<double>>();
            foreach (ObjectId id in all)
            {
                ObjectId st = StyleOf(s, id);
                if (!heights.TryGetValue(st, out List<double> h)) heights[st] = h = new List<double>();
                h.Add(Read(s, reader, id)?.TextHeight ?? 0);
            }
            string Name(ObjectId id) => ((DimStyleTableRecord)s.Tr.GetObject(id, OpenMode.ForRead)).Name;
            string bigger = TextFit.BiggerStyle(heights.Select(k => (Name(k.Key), k.Value.Count, k.Value.OrderBy(x => x).ElementAt(k.Value.Count / 2))));
            var table = (DimStyleTable)s.Tr.GetObject(s.Db.DimStyleTableId, OpenMode.ForRead);
            string head = Lang.T($"選中的標註混用了 {heights.Count} 個標註樣式。", $"选中的标注混用了 {heights.Count} 个标注样式。", $"The selected dimensions use {heights.Count} different styles.");

            SortedDictionary<string, int> failed = Try(s, all, table[bigger], out bool fits);
            if (failed.Count == 0 && fits)
            {
                done = true;
                return Ask(s, head + Lang.T($"文字用較大的樣式「{bigger}」放得下。", $"文字用较大的样式“{bigger}”放得下。", $" The text fits in the bigger style, \"{bigger}\"."), all, table[bigger], bigger)
                    && Switch(s, all, new int[0], table[bigger], bigger);
            }
            string why = failed.Count > 0
                ? Lang.T($"不能都換成較大的樣式「{bigger}」:\n{List(failed)}\n", $"不能都换成较大的样式“{bigger}”:\n{List(failed)}\n", $" Not every dimension can use the bigger style, \"{bigger}\":\n{List(failed)}\n")
                : Lang.T($"文字用較大的樣式「{bigger}」放不下。", $"文字用较大的样式“{bigger}”放不下。", $" The text doesn't fit in the bigger style, \"{bigger}\".");

            string small = s.Set.SmallStyle;
            if (string.IsNullOrEmpty(small) || !table.Has(small) || table[small] == table[bigger])
            {
                s.Print(head + why + Lang.T("DLSET 中沒有選擇可用的較小樣式, 因此保持各標註原來的樣式。", "DLSET 中没有选择可用的较小样式, 因此保持各标注原来的样式。", " No usable smaller style is chosen in DLSET, so every dimension keeps its style."));
                return false;
            }
            done = true;
            failed = Try(s, all, table[small], out _);
            if (failed.Count > 0)
            {
                s.Print(head + why + Lang.T($"也不能都換成「{small}」, 因此沒有更換任何標註:\n{List(failed)}", $"也不能都换成“{small}”, 因此没有更换任何标注:\n{List(failed)}", $" Not every dimension can use \"{small}\" either, so none were switched:\n{List(failed)}"));
                return false;
            }
            return Ask(s, head + why, all, table[small], small) && Switch(s, all, new int[0], table[small], small);
        }

        /// <summary>試換選中的標註(包括收窄文字), 判斷能否更換、文字是否放得下, 然後全部還原。</summary>
        private static SortedDictionary<string, int> Try(Session s, List<ObjectId> all, ObjectId style, out bool fits)
        {
            Transaction outer = s.Tr;
            using (Transaction tr = s.Db.TransactionManager.StartTransaction())
            {
                s.Tr = tr;
                try
                {
                    SortedDictionary<string, int> failed = DimEditor.SwitchAll(s, Others(s, all, style), new int[0], style);
                    fits = false;
                    if (failed.Count == 0)
                    {
                        if (s.Set.NarrowText) NarrowText.Apply(s, lockedToo: true, quiet: true);
                        var reader = new DimReader(s.Db, s.Set);
                        List<DimModel> dims = all.Select(id => Read(s, reader, id)).Where(d => d != null).ToList();
                        foreach (DimModel d in dims) d.Movable = true;
                        fits = TextFit.TooBig(dims).Count == 0;
                    }
                    return failed;
                }
                finally { tr.Abort(); s.Tr = outer; }
            }
        }

        // ---------------- 文字過大 ----------------
        private static bool OfferSmaller(Session s, List<ObjectId> all)
        {
            List<int> big = TextFit.TooBig(s.Scene.Movable);
            if (big.Count == 0) return false;
            string name = s.Set.SmallStyle, found = Lang.T($"有 {big.Count} 個標註的文字比可用空間大。", $"有 {big.Count} 个标注的文字比可用空间大。", $"The text of {big.Count} dimension(s) is too big for its space.");
            if (string.IsNullOrEmpty(name))
            {
                s.Print(found + Lang.T("可在 DLSET 中選擇一個較小的標註樣式供切換; 這次保持原大小。", "可在 DLSET 中选择一个较小的标注样式供切换; 这次保持原大小。", " You can choose a smaller dimension style for this in DLSET. Sizes left as they are."));
                return false;
            }
            var table = (DimStyleTable)s.Tr.GetObject(s.Db.DimStyleTableId, OpenMode.ForRead);
            if (!table.Has(name))
            {
                s.Print(found + Lang.T($"此圖面沒有標註樣式「{name}」, 保持原大小。", $"此图纸没有标注样式“{name}”, 保持原大小。", $" This drawing has no dimension style named \"{name}\". Sizes left as they are."));
                return false;
            }
            ObjectId style = table[name];
            big.RemoveAll(i => StyleOf(s, s.Scene.Ids[i]) == style);
            if (big.Count == 0) return false;   // 已經是較小的樣式, 不再詢問
            return Ask(s, found, all, style, name) && Switch(s, all, big, style, name);
        }

        // ---------------- 公共 ----------------
        /// <summary>詢問是否更換。選「否」返回 false, 選「取消」結束整個命令。</summary>
        private static bool Ask(Session s, string reason, List<ObjectId> all, ObjectId style, string name)
        {
            List<ObjectId> rest = Others(s, all, style);
            int locked = rest.Count(id => ((LayerTableRecord)s.Tr.GetObject(((Dimension)s.Tr.GetObject(id, OpenMode.ForRead)).LayerId, OpenMode.ForRead)).IsLocked);
            string note = locked == 0 ? "" : Lang.T($"\n其中 {locked} 個在鎖定圖層上, 也會更換和移動; 圖層保持鎖定。", $"\n其中 {locked} 个在锁定图层上, 也会更换和移动; 图层保持锁定。",
                $"\n{locked} of them are on locked layers. They will be switched and moved too; the layers stay locked.");
            string ask = reason + Lang.T($"\n要把選中的 {rest.Count} 個標註換成「{name}」嗎?\n選中的標註會重新排距, 手動擺放過的也會移動。{note}\n\n選「否」會按目前大小排版。",
                $"\n要把选中的 {rest.Count} 个标注换成“{name}”吗?\n选中的标注会重新排距, 手动摆放过的也会移动。{note}\n\n选“否”会按当前大小排版。",
                $"\nSwitch {rest.Count} selected dimension(s) to \"{name}\"?\nThe selected dimensions are then re-spaced, including any you placed by hand.{note}\n\nChoose No to keep the current sizes.");
            DialogResult a = MessageBox.Show(ask, "DimLayout", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (a == DialogResult.Cancel) throw new OperationCanceledException();
            if (a != DialogResult.Yes) s.Print(Lang.T("未更換標註樣式。", "未更换标注样式。", "Dimension style not changed."));
            return a == DialogResult.Yes;
        }

        private static bool Switch(Session s, List<ObjectId> all, ICollection<int> big, ObjectId style, string name)
        {
            List<ObjectId> rest = Others(s, all, style);
            SortedDictionary<string, int> failed = DimEditor.SwitchAll(s, rest, big, style);
            if (failed.Count > 0)
            {
                string msg = Lang.T($"沒有更換任何標註, 以免選中的標註出現兩種樣式。不能換成「{name}」的標註:\n{List(failed)}\n\n解決後再執行一次。現在按目前大小排版。",
                    $"没有更换任何标注, 以免选中的标注出现两种样式。不能换成“{name}”的标注:\n{List(failed)}\n\n解决后再执行一次。现在按当前大小排版。",
                    $"No dimensions were switched, so that the selection doesn't end up with two styles. These can't change to \"{name}\":\n{List(failed)}\n\nFix this and run the command again. The layout continues at the current sizes.");
                s.Print(msg);
                MessageBox.Show(msg, "DimLayout", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            s.Print(Lang.T($"已把 {rest.Count} 個標註換成樣式「{name}」。", $"已把 {rest.Count} 个标注换成样式“{name}”。", $"{rest.Count} dimension(s) switched to style \"{name}\"."));

            // 接著由呼叫者重新排距; 選中的標註即使在鎖定圖層上也一併處理, 沒有選中的只作為障礙物
            NarrowText.Apply(s, lockedToo: true);
            s.Scene = CadScene.Build(s.Tr, s.Db, s.Selection, s.Set, s.Tick, lockedToo: true);
            return true;
        }

        /// <summary>按目前字高重新排距: 各排可以內移靠近圖形; 會使重疊變多的組保持不動。</summary>
        public static void Respace(Session s, CadScene scene, DimEditor ed)
        {
            int n = ArrangePlanner.Execute(ArrangePlanner.Plan(scene.Movable.ToList(), scene.Engine, s.Set, s.Tick, noWorse: true), scene.Engine, ed, s.Tick);
            n += ed.ShiftLines(AlignPlanner.SnapRows(scene.Movable, s.Set), scene.Engine, s.Tick);
            s.Print(Lang.T($"重新排距: 移動 {n} 個標註。", $"重新排距: 移动 {n} 个标注。", $"Re-spaced: {n} dimension(s) moved."));
        }

        private static string List(SortedDictionary<string, int> failed) => string.Join("\n", failed.Select(f => $"- {f.Value}: {f.Key}"));

        private static DimModel Read(Session s, DimReader reader, ObjectId id)
        {
            try { return reader.Read(s.Tr, (Dimension)s.Tr.GetObject(id, OpenMode.ForRead), 0); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
        }

        private static List<ObjectId> Others(Session s, List<ObjectId> all, ObjectId style) => all.Where(id => StyleOf(s, id) != style).ToList();

        /// <summary>標註使用的樣式; 子樣式(如 A$0)視為其父樣式。</summary>
        private static ObjectId StyleOf(Session s, ObjectId dim)
        {
            ObjectId id = ((Dimension)s.Tr.GetObject(dim, OpenMode.ForRead)).DimensionStyle;
            string name = ((DimStyleTableRecord)s.Tr.GetObject(id, OpenMode.ForRead)).Name;
            int k = name.LastIndexOf('$');
            if (k <= 0 || k != name.Length - 2 || !char.IsDigit(name[k + 1])) return id;
            var table = (DimStyleTable)s.Tr.GetObject(s.Db.DimStyleTableId, OpenMode.ForRead);
            return table.Has(name.Substring(0, k)) ? table[name.Substring(0, k)] : id;
        }
    }
}
