using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(DimLayout.Commands.UpdateCommand))]

namespace DimLayout.Commands
{
    /// <summary>
    /// DLUPDATE 立即檢查更新; 另外啟動時自動檢查(每天最多一次)。
    /// 網路和磁碟操作在背景執行緒, 背景執行緒不呼叫任何 AutoCAD API, 提示訊息在 Idle 事件中由主執行緒輸出。
    /// </summary>
    public sealed class UpdateCommand
    {
        private static readonly ConcurrentQueue<string> Messages = new ConcurrentQueue<string>();
        private static int _running;
        private static volatile bool _manual;
        private static readonly Assembly Self = typeof(UpdateCommand).Assembly;
        private static string StampFile => Path.Combine(Path.GetDirectoryName(LayoutSettings.DefaultPath), "last-update-check");

        [CommandMethod("DLUPDATE", CommandFlags.Modal)]
        public void Update()
        {
            string v = Updater.Normalize(Self.GetName().Version).ToString();
            LayoutSettings s = LayoutSettings.Load();
            Lang.Use(s.Language);
            bool started = Start(s.UpdateSource, true);
            AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                started ? Lang.T($"\nDimLayout 目前版本 {v}, 正在背景檢查更新...", $"\nDimLayout 当前版本 {v}, 正在后台检查更新...", $"\nDimLayout {v}: checking for updates in the background...") : Lang.T("\n正在檢查更新, 請稍候。", "\n正在检查更新, 请稍候。", "\nAn update check is already running, please wait."));
        }

        /// <summary>外掛載入時呼叫。</summary>
        internal static void OnStartup()
        {
            LayoutSettings s = LayoutSettings.Load();
            Lang.Use(s.Language);
            if (!s.AutoUpdate || s.UpdateSource.Length == 0) return;
            try
            {
                if (File.Exists(StampFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(StampFile)).Duration() < TimeSpan.FromHours(24)) return;
            }
            catch (IOException) { return; }
            Start(s.UpdateSource, false);
        }

        private static bool Start(string source, bool manual)
        {
            if (Interlocked.Exchange(ref _running, 1) == 1) return false;
            _manual = manual;
            AcApp.Idle += Flush;
            Task.Run(() =>
            {
                try
                {
                    Version cur = Self.GetName().Version;
                    string bundle = Updater.FindBundle(Self.Location);
                    if (bundle != null) Updater.CleanOld(bundle, cur);
                    var u = new Updater(source, cur, bundle);
                    UpdateStatus st = u.Run();
                    Directory.CreateDirectory(Path.GetDirectoryName(StampFile));
                    File.WriteAllText(StampFile, "");
                    if (st == UpdateStatus.Installed) Messages.Enqueue(Lang.T($"DimLayout {u.Latest} 已安裝, 重新啟動 AutoCAD 後生效。", $"DimLayout {u.Latest} 已安装, 重启 AutoCAD 后生效。", $"DimLayout {u.Latest} installed. Restart AutoCAD to use it."));
                    else if (st == UpdateStatus.AlreadyInstalled) Messages.Enqueue(Lang.T($"DimLayout {u.Latest} 此前已安裝, 重新啟動 AutoCAD 後生效。", $"DimLayout {u.Latest} 此前已安装, 重启 AutoCAD 后生效。", $"DimLayout {u.Latest} is already installed. Restart AutoCAD to use it."));
                    else if (st == UpdateStatus.AvailableNotBundle) Messages.Enqueue(Lang.T($"DimLayout 有新版本 {u.Latest}。目前是用 NETLOAD 手動載入的, 無法自動安裝, 請按說明安裝 bundle。", $"DimLayout 有新版本 {u.Latest}。当前是用 NETLOAD 手动加载的, 无法自动安装, 请按说明安装 bundle。", $"DimLayout {u.Latest} is available. This copy was loaded with NETLOAD and cannot update itself; install the bundle as described in the README."));
                    else if (manual) Messages.Enqueue(Lang.T($"DimLayout 已是最新版本 {Updater.Normalize(cur)}。", $"DimLayout 已是最新版本 {Updater.Normalize(cur)}。", $"DimLayout {Updater.Normalize(cur)} is up to date."));
                }
                catch (System.Exception ex)
                {
                    // 自動檢查失敗(如斷網)不打擾使用者; 手動檢查時給出原因
                    System.Diagnostics.Trace.WriteLine(ex);
                    if (manual) Messages.Enqueue(Lang.T("DimLayout 更新失敗, 目前版本不受影響: ", "DimLayout 更新失败, 当前版本不受影响: ", "DimLayout update failed; the current version is unaffected: ") + ex.GetBaseException().Message);
                }
                finally { Volatile.Write(ref _running, 0); }
            });
            return true;
        }

        private static void Flush(object sender, EventArgs e)
        {
            // 先讀狀態再取訊息, 保證最後一條訊息不會漏掉
            bool done = Volatile.Read(ref _running) == 0;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string last = null;
            while (Messages.TryDequeue(out string m)) { last = m; doc.Editor.WriteMessage("\n" + m + "\n"); doc.Editor.PostCommandPrompt(); }
            if (!done) return;
            AcApp.Idle -= Flush;
            // 按鈕觸發的更新用對話框告知結果; 啟動時的自動檢查只寫命令列, 不打斷工作
            if (_manual && last != null) AcApp.ShowAlertDialog(last);
        }
    }
}
