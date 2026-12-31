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
    /// <summary>一次命令执行的上下文。</summary>
    internal sealed class Session
    {
        public Document Doc; public Database Db; public Editor Ed; public Transaction Tr;
        public LayoutSettings Set; public ICollection<ObjectId> Selection; public CadScene Scene;
        private int _n;

        /// <summary>用户按下 ESC 时抛出异常, 由外层回滚。每 64 次检查一次, 避免拖慢速度。</summary>
        public void Tick()
        {
            if ((_n++ & 63) == 0 && HostApplicationServices.Current.UserBreak())
                throw new OperationCanceledException();
        }
        public void Print(string s) => Ed.WriteMessage("\n" + s);

        public void PrintSkipped()
        {
            CadScene s = Scene;
            Print($"选中标注 {s.Selected} 个, 处理 {s.Scene.Dims.Count(d => d.Target)} 个; 跳过: 锁定图层 {s.Locked} 个, "
                + $"不支持的类型 {s.Unsupported} 个, 关闭/冻结图层 {s.Hidden} 个, 无法读取 {s.Unreadable} 个。");
            if (s.Ignored.Count > 0)
                Print("未作为障碍物的对象: " + string.Join(", ", s.Ignored.Select(k => $"{k.Key}×{k.Value}")) + "。");
        }
        public void PrintFailures(DimEditor e)
        {
            if (e.Failures > 0) Print($"有 {e.Failures} 次修改未通过核对, 已逐个还原。最近原因: {e.LastError}");
        }
    }

    /// <summary>
    /// 所有命令的统一入口: 选择、文档锁定、事务、取消、异常处理。
    /// 整个命令只有一个外层事务, 出错或取消时全部回滚; AutoCAD 把一个命令的修改记为一个撤销步骤。
    /// </summary>
    internal static class CommandHost
    {
        public const CommandFlags Flags = CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw;

        /// <param name="prompt">选择后、事务开始前的附加提示; 返回 false 表示用户取消。</param>
        /// <param name="body">命令主体。</param>
        /// <param name="after">事务结束后的交互(如浏览重叠处)。</param>
        public static void Run(string name, bool modifies, Func<Session, bool> prompt, Action<Session> body, Action<Session> after = null)
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var s = new Session { Doc = doc, Db = doc.Database, Ed = doc.Editor };
            try
            {
                Highlighter.Clear();
                s.Set = LayoutSettings.Load();
                s.Selection = Select(s.Ed);
                if (s.Selection == null || (prompt != null && !prompt(s))) { s.Print("已取消。"); return; }

                using (doc.LockDocument())
                using (Transaction tr = s.Db.TransactionManager.StartTransaction())
                {
                    s.Tr = tr;
                    s.Scene = CadScene.Build(tr, s.Db, s.Selection, s.Set, s.Tick);
                    s.PrintSkipped();
                    body(s);
                    if (modifies) tr.Commit(); else tr.Abort();
                }
                s.Tr = null;
                after?.Invoke(s);
            }
            catch (OperationCanceledException) { s.Print(name + " 已取消, 图纸未修改。"); }
            catch (System.Exception ex)
            {
                // 事务随 using 释放而回滚
                Highlighter.Clear();
                s.Print($"{name} 出错, 已回滚全部修改: {ex.Message}");
                System.Diagnostics.Trace.WriteLine(ex);
            }
        }

        private static ICollection<ObjectId> Select(Editor ed)
        {
            // 过滤器用通配符, 也能选到弧长等标注, 以便报告"不支持"的数量
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "*DIMENSION") });
            PromptSelectionResult r = ed.SelectImplied();
            if (r.Status == PromptStatus.OK)
            {
                ObjectId[] dims = r.Value.GetObjectIds().Where(IsDim).ToArray();
                ed.SetImpliedSelection(new ObjectId[0]);
                if (dims.Length > 0) return dims;
            }
            var opt = new PromptSelectionOptions { MessageForAdding = "\n选择标注(可框选; 输入 ALL 全选; 直接回车可选择处理全部)" };
            r = ed.GetSelection(opt, filter);
            if (r.Status == PromptStatus.OK) return r.Value.GetObjectIds();
            if (r.Status != PromptStatus.Error) return null;   // ESC

            var k = new PromptKeywordOptions("\n未选择标注, 是否处理当前空间的全部标注?") { AllowNone = true };
            k.Keywords.Add("Yes", "Y", "是(Y)"); k.Keywords.Add("No", "N", "否(N)");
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
