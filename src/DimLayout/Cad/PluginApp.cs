using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(PluginApp))]

namespace DimLayout.Cad
{
    /// <summary>外掛載入/解除安裝。切換或關閉圖面時清除臨時高亮。</summary>
    public sealed partial class PluginApp : IExtensionApplication
    {
        public void Initialize()
        {
            AcApp.DocumentManager.DocumentToBeDeactivated += OnLeave;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnLeave;
            try { ApplyWatch(LayoutSettings.Load()); }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            try { ApplyRibbon(LayoutSettings.Load()); }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            // 更新檢查出任何問題都不能妨礙外掛載入
            try { Commands.UpdateCommand.OnStartup(); }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
        /// <summary>設定儲存後呼叫, 使自動重排的開關和功能區的語言立即生效。</summary>
        internal static void OnSettingsChanged(LayoutSettings s) { ApplyWatch(s); ApplyRibbon(s); }
        /// <summary>由第 5 階段的 LayoutWatcher 實作; 只編譯前幾階段時, 呼叫會被編譯器移除。</summary>
        static partial void ApplyWatch(LayoutSettings s);
        /// <summary>由第 5 階段的 RibbonHost 實作。</summary>
        static partial void ApplyRibbon(LayoutSettings s);
        public void Terminate() { }
        private static void OnLeave(object sender, DocumentCollectionEventArgs e) => Highlighter.Clear();
    }
}
