using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace DimLayout.Cad
{
    /// <summary>一次命令執行的上下文。</summary>
    internal sealed class Session
    {
        public Document Doc; public Database Db; public Editor Ed; public Transaction Tr;
        public LayoutSettings Set; public ICollection<ObjectId> Selection; public CadScene Scene;
        private int _n;

        /// <summary>使用者按下 ESC 時拋出例外, 由外層復原。每 64 次檢查一次, 避免拖慢速度。</summary>
        public void Tick()
        {
            if ((_n++ & 63) == 0 && HostApplicationServices.Current.UserBreak())
                throw new OperationCanceledException();
        }
        public void Print(string s) => Ed.WriteMessage("\n" + s);

        public void PrintSkipped()
        {
            CadScene s = Scene;
            Print(Lang.T($"選中標註 {s.Selected} 個, 處理 {s.Scene.Dims.Count(d => d.Target)} 個; 跳過: 鎖定圖層 {s.Locked} 個, ", $"选中标注 {s.Selected} 个, 处理 {s.Scene.Dims.Count(d => d.Target)} 个; 跳过: 锁定图层 {s.Locked} 个, ", $"Dimensions selected: {s.Selected}, processed: {s.Scene.Dims.Count(d => d.Target)}; skipped: on locked layers {s.Locked}, ")
                + Lang.T($"不支援的類型 {s.Unsupported} 個, 關閉/凍結圖層 {s.Hidden} 個, 無法讀取 {s.Unreadable} 個。", $"不支持的类型 {s.Unsupported} 个, 关闭/冻结图层 {s.Hidden} 个, 无法读取 {s.Unreadable} 个。", $"unsupported type {s.Unsupported}, on off/frozen layers {s.Hidden}, unreadable {s.Unreadable}."));
            if (s.Ignored.Count > 0)
                Print(Lang.T("未作為障礙物的物件: ", "未作为障碍物的对象: ", "Objects not treated as obstacles: ") + string.Join(", ", s.Ignored.Select(k => $"{k.Key}×{k.Value}")) + "。");
        }
        /// <summary>耗時和實際讀取的物件數, 方便比較不同圖面和版本。不含等待使用者回答的時間。</summary>
        public void PrintTime()
        {
            double read = Perf.Read.Seconds, redraw = Perf.Redraw.Seconds, total = Perf.Total.Seconds - Perf.Wait.Seconds, other = Math.Max(0, total - read - redraw);
            Print(Lang.T($"耗時 {total:0.00} 秒: 讀取圖面 {read:0.00}, 更新標註 {redraw:0.00}, 計算和其他 {other:0.00}。附近的物件讀取了 {Scene.Loaded} 個, 共 {Scene.Total} 個。",
                $"耗时 {total:0.00} 秒: 读取图纸 {read:0.00}, 更新标注 {redraw:0.00}, 计算和其他 {other:0.00}。附近的对象读取了 {Scene.Loaded} 个, 共 {Scene.Total} 个。",
                $"Time: {total:0.00} s (reading the drawing {read:0.00}, updating dimensions {redraw:0.00}, calculating and other {other:0.00}). Read {Scene.Loaded} of {Scene.Total} other objects in this space."));
        }
        public void PrintFailures(DimEditor e)
        {
            if (e.Failures > 0) Print(Lang.T($"有 {e.Failures} 次修改未通過核對, 已逐個還原。最近原因: {e.LastError}", $"有 {e.Failures} 次修改未通过核对, 已逐个还原。最近原因: {e.LastError}", $"{e.Failures} change(s) failed verification and were individually reverted. Latest reason: {e.LastError}"));
        }
    }

    /// <summary>
    /// 所有命令的統一入口: 選擇、文件鎖定、交易、取消、例外處理。
    /// 整個命令只有一個外層交易, 出錯或取消時全部復原; AutoCAD 把一個命令的修改記為一個復原步驟。
    /// </summary>
    internal static class CommandHost
    {
        public const CommandFlags Flags = CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw;

        /// <param name="prompt">選擇後、交易開始前的附加提示; 返回 false 表示使用者取消。</param>
        /// <param name="body">命令主體。</param>
        /// <param name="after">交易結束後的互動(如瀏覽重疊處)。</param>
        /// <param name="build">自訂場景的讀取方式; 給定時不提示選擇。</param>
        public static void Run(string name, bool modifies, Func<Session, bool> prompt, Action<Session> body, Action<Session> after = null,
                               Func<Session, CadScene> build = null)
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var s = new Session { Doc = doc, Db = doc.Database, Ed = doc.Editor };
            try
            {
                Highlighter.Clear();
                s.Set = LayoutSettings.Load();
                Lang.Use(s.Set.Language);
                if (build == null) s.Selection = Select(s.Ed);
                if ((build == null && s.Selection == null) || (prompt != null && !prompt(s))) { s.Print(Lang.T("已取消。", "已取消。", "Cancelled.")); return; }

                Perf.Reset();
                using (Perf.Total.Time())
                using (doc.LockDocument())
                using (Transaction tr = s.Db.TransactionManager.StartTransaction())
                {
                    s.Tr = tr;
                    s.Scene = build != null ? build(s) : CadScene.Build(tr, s.Db, s.Selection, s.Set, s.Tick);
                    if (build == null) s.PrintSkipped();
                    body(s);
                    if (modifies) tr.Commit(); else tr.Abort();
                }
                s.Tr = null;
                if (build == null) s.PrintTime();
                after?.Invoke(s);
            }
            catch (OperationCanceledException) { s.Print(name + Lang.T(" 已取消, 圖面未修改。", " 已取消, 图纸未修改。", " cancelled. The drawing was not modified.")); }
            catch (System.Exception ex)
            {
                // 交易隨 using 釋放而復原
                Highlighter.Clear();
                s.Print(Lang.T($"{name} 出錯, 已復原全部修改: {ex.Message}", $"{name} 出错, 已回滚全部修改: {ex.Message}", $"{name} failed. All changes were rolled back: {ex.Message}"));
                System.Diagnostics.Trace.WriteLine(ex);
            }
        }

        private static ICollection<ObjectId> Select(Editor ed)
        {
            // 過濾器用萬用字元, 也能選到弧長等標註, 以便報告"不支援"的數量
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "*DIMENSION") });
            PromptSelectionResult r = ed.SelectImplied();
            if (r.Status == PromptStatus.OK)
            {
                ObjectId[] dims = r.Value.GetObjectIds().Where(IsDim).ToArray();
                ed.SetImpliedSelection(new ObjectId[0]);
                if (dims.Length > 0) return dims;
            }
            var opt = new PromptSelectionOptions { MessageForAdding = Lang.T("\n選擇標註(可框選; 輸入 ALL 全選; 直接按 Enter 可選擇處理全部)", "\n选择标注(可框选; 输入 ALL 全选; 直接回车可选择处理全部)", "\nSelect dimensions (window select, type ALL, or press Enter to process everything)") };
            r = ed.GetSelection(opt, filter);
            if (r.Status == PromptStatus.OK) return r.Value.GetObjectIds();
            if (r.Status != PromptStatus.Error) return null;   // ESC

            var k = new PromptKeywordOptions(Lang.T("\n未選擇標註, 是否處理目前空間的全部標註?", "\n未选择标注, 是否处理当前空间的全部标注?", "\nNothing selected. Process all dimensions in the current space?")) { AllowNone = true };
            k.Keywords.Add("Yes", "Y", Lang.T("是(Y)", "是(Y)", "Yes")); k.Keywords.Add("No", "N", Lang.T("否(N)", "否(N)", "No"));
            k.Keywords.Default = "Yes";
            PromptResult kr = ed.GetKeywords(k);
            if (kr.Status != PromptStatus.OK || kr.StringResult != "Yes") return null;
            r = ed.SelectAll(filter);
            return r.Status == PromptStatus.OK ? r.Value.GetObjectIds() : new ObjectId[0];
        }

        private static readonly RXClass DimClass = RXObject.GetClass(typeof(Dimension));
        private static bool IsDim(ObjectId id) => id.ObjectClass.IsDerivedFrom(DimClass);
    }
}
