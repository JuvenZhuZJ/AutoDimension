using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(DimLayout.Commands.LayoutWatcher))]

namespace DimLayout.Cad
{
    public sealed partial class PluginApp
    {
        static partial void ApplyWatch(LayoutSettings s) => Commands.LayoutWatcher.Apply(s.AutoLayout);
    }
}

namespace DimLayout.Commands
{
    /// <summary>
    /// 圖面改動後自動重排標註(預設關閉, 用 DLWATCH 或 DLSET 開啟)。
    /// 1. 資料庫事件中只記錄改動過的物件 ID, 絕不修改圖面;
    /// 2. 命令結束且 AutoCAD 空閒後, 先唯讀檢查受影響的標註是否需要移動;
    /// 3. 確實需要時才送出 DLREFRESH 命令, 所以重排是一個獨立的復原步驟。
    /// 只移動了標註(沒有改動圖形)時不介入, 以免覆蓋使用者的手動調整。
    /// </summary>
    public sealed class LayoutWatcher
    {
        private const int MaxChanged = 5000, MaxAffected = 200;

        // 復原/重做必須原樣還原; 本外掛自己的命令不能觸發自己
        private static readonly HashSet<string> IgnoredCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "U", "UNDO", "REDO", "MREDO", "DLCHECK", "DLAVOID", "DLARRANGE", "DLALIGN", "DLAUTO", "DLREFRESH", "DLSET", "DLWATCH", "DLCLEAR", "DLUPDATE" };

        /// <summary>一次待處理的改動。</summary>
        private sealed class Changes
        {
            public readonly HashSet<ObjectId> Geometry = new HashSet<ObjectId>(), NewDims = new HashSet<ObjectId>(), OldDims = new HashSet<ObjectId>();
            public bool Overflow;
            public bool Relevant => Overflow || Geometry.Count > 0 || NewDims.Count > 0;
        }

        private sealed class Watch
        {
            public Document Doc; public Database Db; public Changes Now = new Changes(); public Changes Request; public bool Ignoring;
        }

        private static readonly Dictionary<Document, Watch> Watches = new Dictionary<Document, Watch>();
        private static AutoLayoutMode _mode = AutoLayoutMode.Off;
        private static bool _hooked, _idle;

        // ---------------- 開關 ----------------
        [CommandMethod("DLWATCH", CommandFlags.Modal)]
        public void Toggle()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                LayoutSettings s = LayoutSettings.Load();
                Lang.Use(s.Language);
                var o = new PromptKeywordOptions(Lang.T("\n圖面改動後自動重排標註", "\n图纸改动后自动重排标注", "\nRe-layout dimensions after drawing changes"))
                { AllowNone = true };
                o.Keywords.Add("Off", "O", Lang.T("關閉(O)", "关闭(O)", "Off"));
                o.Keywords.Add("Avoid", "A", Lang.T("只避讓(A)", "只避让(A)", "Avoid"));
                o.Keywords.Add("Full", "F", Lang.T("整理並避讓(F)", "整理并避让(F)", "Full"));
                o.Keywords.Default = s.AutoLayout.ToString();
                PromptResult r = doc.Editor.GetKeywords(o);
                if (r.Status != PromptStatus.OK) return;
                s.AutoLayout = (AutoLayoutMode)Enum.Parse(typeof(AutoLayoutMode), r.StringResult);
                s.Save();
                PluginApp.OnSettingsChanged(s);
                doc.Editor.WriteMessage(s.AutoLayout == AutoLayoutMode.Off
                    ? Lang.T("\n自動重排已關閉。", "\n自动重排已关闭。", "\nAutomatic re-layout is off.")
                    : Lang.T("\n自動重排已開啟。每次重排都可用 U 單獨復原。", "\n自动重排已开启。每次重排都可用 U 单独撤销。",
                             "\nAutomatic re-layout is on. Each re-layout can be undone separately with U."));
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage(Lang.T("\nDLWATCH 出錯: ", "\nDLWATCH 出错: ", "\nDLWATCH failed: ") + ex.Message); }
        }

        internal static void Apply(AutoLayoutMode mode)
        {
            _mode = mode;
            if (mode == AutoLayoutMode.Off)
            {
                foreach (Watch w in Watches.Values.ToList()) Detach(w);
                return;
            }
            if (!_hooked)
            {
                _hooked = true;
                AcApp.DocumentManager.DocumentCreated += (o, e) => { if (_mode != AutoLayoutMode.Off) Attach(e.Document); };
                AcApp.DocumentManager.DocumentToBeDestroyed += (o, e) => { if (Watches.TryGetValue(e.Document, out Watch w)) Detach(w); };
            }
            foreach (Document d in AcApp.DocumentManager) Attach(d);
        }

        private static void Attach(Document d)
        {
            if (d == null || Watches.ContainsKey(d)) return;
            Watches[d] = new Watch { Doc = d, Db = d.Database };
            d.CommandWillStart += OnStart;
            d.CommandEnded += OnEnd; d.CommandCancelled += OnEnd; d.CommandFailed += OnEnd;
            d.Database.ObjectAppended += OnAppended; d.Database.ObjectModified += OnModified;
        }

        private static void Detach(Watch w)
        {
            Watches.Remove(w.Doc);
            w.Doc.CommandWillStart -= OnStart;
            w.Doc.CommandEnded -= OnEnd; w.Doc.CommandCancelled -= OnEnd; w.Doc.CommandFailed -= OnEnd;
            w.Db.ObjectAppended -= OnAppended; w.Db.ObjectModified -= OnModified;
        }

        // ---------------- 記錄改動(唯讀, 不得拋出例外) ----------------
        private static void OnStart(object sender, CommandEventArgs e)
        {
            if (!(sender is Document d) || !Watches.TryGetValue(d, out Watch w) || !IgnoredCommands.Contains(e.GlobalCommandName)) return;
            w.Ignoring = true;
            w.Now = new Changes();      // 之前尚未處理的改動也作廢, 避免剛復原又被重排
        }

        private static void OnEnd(object sender, CommandEventArgs e)
        {
            // 取消的命令也要處理: 例如 LINE 用 ESC 結束時, 線段已經畫好
            if (!(sender is Document d) || !Watches.TryGetValue(d, out Watch w)) return;
            if (w.Ignoring && IgnoredCommands.Contains(e.GlobalCommandName)) { w.Ignoring = false; w.Now = new Changes(); return; }
            if (!w.Now.Relevant || _idle) return;
            _idle = true;
            AcApp.Idle += OnIdle;
        }

        private static void OnAppended(object sender, ObjectEventArgs e) => Record(sender, e.DBObject, true);
        private static void OnModified(object sender, ObjectEventArgs e) => Record(sender, e.DBObject, false);

        private static void Record(object sender, DBObject o, bool added)
        {
            try
            {
                if (!(o is Entity) || !(sender is Database db)) return;
                Watch w = null;
                foreach (Watch x in Watches.Values) if (x.Db == db) { w = x; break; }
                // 標註圖塊內部的圖元也會觸發事件, 只關心直接位於目前空間的物件
                if (w == null || w.Ignoring || w.Now.Overflow || o.OwnerId != db.CurrentSpaceId) return;
                Changes c = w.Now;
                if (o is Dimension) (added ? c.NewDims : c.OldDims).Add(o.ObjectId);
                else if (!(o is Viewport)) c.Geometry.Add(o.ObjectId);
                if (c.Geometry.Count + c.NewDims.Count + c.OldDims.Count > MaxChanged) c.Overflow = true;
            }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }

        // ---------------- 空閒時檢查 ----------------
        private static void OnIdle(object sender, EventArgs e)
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc != null && !doc.Editor.IsQuiescent) return;     // 仍有命令在執行, 等下一次空閒
            AcApp.Idle -= OnIdle;
            _idle = false;
            if (doc == null || !Watches.TryGetValue(doc, out Watch w)) return;
            Changes c = w.Now;
            w.Now = new Changes();
            if (!c.Relevant || _mode == AutoLayoutMode.Off) return;
            try
            {
                if (Convert.ToInt32(AcApp.GetSystemVariable("BLOCKEDITOR")) != 0) return;   // 圖塊編輯器中不處理
                var s = new Session { Doc = doc, Db = doc.Database, Ed = doc.Editor, Set = LayoutSettings.Load() };
                Lang.Use(s.Set.Language);
                if (c.Overflow) { TooMany(s); return; }
                bool needed;
                using (Transaction tr = s.Db.TransactionManager.StartOpenCloseTransaction())
                {
                    s.Tr = tr;
                    s.Scene = BuildScene(s, c, out bool tooMany);
                    if (tooMany) { TooMany(s); return; }
                    needed = s.Scene.Movable.Any() && (s.Scene.Engine.DetectAll().Count > 0
                        || (_mode == AutoLayoutMode.Full && ArrangePlanner.Plan(s.Scene.Movable, s.Scene.Engine, s.Set).Moves.Count > 0));
                }
                if (!needed) return;
                w.Request = c;
                doc.SendStringToExecute("DLREFRESH ", true, false, false);
            }
            catch (System.Exception ex)
            {
                // 檢查是唯讀的, 失敗時圖面沒有任何改動
                System.Diagnostics.Trace.WriteLine(ex);
                doc.Editor.WriteMessage(Lang.T("\n自動重排檢查失敗: ", "\n自动重排检查失败: ", "\nAutomatic re-layout check failed: ") + ex.Message);
            }
        }

        private static void TooMany(Session s) => s.Print(Lang.T("改動範圍較大, 未自動重排。需要時請執行 DLAUTO。\n",
            "改动范围较大, 未自动重排。需要时请运行 DLAUTO。\n", "Large change: dimensions were not re-laid out automatically. Run DLAUTO if needed.\n"));

        private static CadScene BuildScene(Session s, Changes c, out bool tooMany)
        {
            var boxes = new List<Box>();
            var reader = new GeometryReader(() => s.Tr, _ => false);
            foreach (ObjectId id in c.Geometry)
            {
                if (id.IsErased || !(s.Tr.GetObject(id, OpenMode.ForRead) is Entity e)) continue;
                var shape = new GeometryReader.Shape();
                reader.ReadSafe(e, shape);
                // 按線段而不是整體外框判斷, 否則改動圖框會影響整張圖
                boxes.AddRange(shape.Segs.Select(x => x.Box));
                boxes.AddRange(shape.Texts.Select(x => x.Box));
            }
            bool many = false;
            CadScene cs = CadScene.Build(s.Tr, s.Db, null, s.Set, s.Tick, scene =>
            {
                List<DimModel> dims = scene.Scene.Dims;
                List<int> touched = Enumerable.Range(0, dims.Count)
                    .Where(i => c.NewDims.Contains(scene.Ids[i]) || c.OldDims.Contains(scene.Ids[i])).ToList();
                HashSet<int> hit = ChangeScope.Affected(dims, touched, boxes, _mode == AutoLayoutMode.Full, s.Set);
                many = hit.Count > MaxAffected;
                if (many) hit.Clear();
                foreach (DimModel d in dims)
                    if (!hit.Contains(d.Index)) d.Target = d.Movable = false;   // 其餘標註只作障礙物
                return ChangeScope.Region(dims, hit, s.Set);
            });
            tooMany = many;
            return cs;
        }

        // ---------------- 真正修改 ----------------
        /// <summary>內部命令, 由空閒檢查送出; NoHistory 使按 Enter 仍重複使用者自己的上一個命令。</summary>
        [CommandMethod("DLREFRESH", CommandHost.Flags | CommandFlags.NoHistory)]
        public void Refresh()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            Changes c = null;
            if (doc != null && Watches.TryGetValue(doc, out Watch w)) { c = w.Request; w.Request = null; }
            if (c == null) return;
            CommandHost.Run("DLREFRESH", true, null,
                s =>
                {
                    var ed = new DimEditor(s.Db, s.Scene);
                    int before = s.Scene.Engine.DetectAll(s.Tick).Count, arranged = 0;
                    if (_mode == AutoLayoutMode.Full)
                        arranged = ArrangePlanner.Execute(ArrangePlanner.Plan(s.Scene.Movable, s.Scene.Engine, s.Set, s.Tick), s.Scene.Engine, ed, s.Tick);
                    AvoidResult r = AvoidSolver.RunAll(s.Scene.Engine, s.Set, ed, s.Tick);
                    arranged += r.Rows;
                    s.Print(Lang.T($"自動重排: 整理 {arranged} 個, 避讓 {r.Moved.Count} 個標註; 附近重疊 {before} 處 -> {r.After} 處。輸入 U 可單獨復原。",
                        $"自动重排: 整理 {arranged} 个, 避让 {r.Moved.Count} 个标注; 附近重叠 {before} 处 -> {r.After} 处。输入 U 可单独撤销。",
                        $"Automatic re-layout: {arranged} arranged, {r.Moved.Count} moved to avoid; nearby overlaps {before} -> {r.After}. U undoes only this step."));
                    s.PrintFailures(ed);
                },
                null, s => BuildScene(s, c, out _));
        }
    }
}
