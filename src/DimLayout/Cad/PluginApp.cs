using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Cad;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(PluginApp))]

namespace DimLayout.Cad
{
    /// <summary>插件加载/卸载。切换或关闭图纸时清除临时高亮。</summary>
    public sealed class PluginApp : IExtensionApplication
    {
        public void Initialize()
        {
            AcApp.DocumentManager.DocumentToBeDeactivated += OnLeave;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnLeave;
            // 更新检查出任何问题都不能妨碍插件加载
            try { Commands.UpdateCommand.OnStartup(); }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
        public void Terminate() { }
        private static void OnLeave(object sender, DocumentCollectionEventArgs e) => Highlighter.Clear();
    }
}
