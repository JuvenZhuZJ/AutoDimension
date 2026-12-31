using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(PluginApp))]

namespace DimLayout.Cad
{
    /// <summary>外掛載入/解除安裝。切換或關閉圖面時清除臨時高亮。</summary>
    public sealed class PluginApp : IExtensionApplication
    {
        public void Initialize()
        {
            AcApp.DocumentManager.DocumentToBeDeactivated += OnLeave;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnLeave;
            // 更新檢查出任何問題都不能妨礙外掛載入
            try { Commands.UpdateCommand.OnStartup(); }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
        public void Terminate() { }
        private static void OnLeave(object sender, DocumentCollectionEventArgs e) => Highlighter.Clear();
    }
}
