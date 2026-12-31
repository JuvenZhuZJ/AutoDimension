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
    /// DLUPDATE 立即检查更新; 另外启动时自动检查(每天最多一次)。
    /// 网络和磁盘操作在后台线程, 后台线程不调用任何 AutoCAD API, 提示信息在 Idle 事件中由主线程输出。
    /// </summary>
    public sealed class UpdateCommand
    {
        private static readonly ConcurrentQueue<string> Messages = new ConcurrentQueue<string>();
        private static int _running;
        private static readonly Assembly Self = typeof(UpdateCommand).Assembly;
        private static string StampFile => Path.Combine(Path.GetDirectoryName(LayoutSettings.DefaultPath), "last-update-check");

        [CommandMethod("DLUPDATE", CommandFlags.Modal)]
        public void Update()
        {
            string v = Updater.Normalize(Self.GetName().Version).ToString();
            bool started = Start(LayoutSettings.Load().UpdateSource, true);
            AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                started ? $"\nDimLayout 当前版本 {v}, 正在后台检查更新..." : "\n正在检查更新, 请稍候。");
        }

        /// <summary>插件加载时调用。</summary>
        internal static void OnStartup()
        {
            LayoutSettings s = LayoutSettings.Load();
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
                    if (st == UpdateStatus.Installed) Messages.Enqueue($"DimLayout {u.Latest} 已安装, 重启 AutoCAD 后生效。");
                    else if (st == UpdateStatus.AlreadyInstalled) Messages.Enqueue($"DimLayout {u.Latest} 此前已安装, 重启 AutoCAD 后生效。");
                    else if (st == UpdateStatus.AvailableNotBundle) Messages.Enqueue($"DimLayout 有新版本 {u.Latest}。当前是用 NETLOAD 手动加载的, 无法自动安装, 请按说明安装 bundle。");
                    else if (manual) Messages.Enqueue($"DimLayout 已是最新版本 {Updater.Normalize(cur)}。");
                }
                catch (System.Exception ex)
                {
                    // 自动检查失败(如断网)不打扰用户; 手动检查时给出原因
                    System.Diagnostics.Trace.WriteLine(ex);
                    if (manual) Messages.Enqueue("DimLayout 更新失败, 当前版本不受影响: " + ex.GetBaseException().Message);
                }
                finally { Volatile.Write(ref _running, 0); }
            });
            return true;
        }

        private static void Flush(object sender, EventArgs e)
        {
            // 先读状态再取消息, 保证最后一条消息不会漏掉
            bool done = Volatile.Read(ref _running) == 0;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            while (Messages.TryDequeue(out string m)) { doc.Editor.WriteMessage("\n" + m + "\n"); doc.Editor.PostCommandPrompt(); }
            if (done) AcApp.Idle -= Flush;
        }
    }
}
