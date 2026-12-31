using System;
using System.Windows.Input;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace DimLayout.Cad
{
    public sealed partial class PluginApp
    {
        static partial void ApplyRibbon(LayoutSettings s) => Commands.RibbonHost.Apply(s);
    }
}

namespace DimLayout.Commands
{
    /// <summary>
    /// 把索引標籤加入 AutoCAD 功能區。載入外掛時功能區可能尚未建立, 切換工作區又會重建功能區,
    /// 因此都等到空閒時再檢查, 缺少時補上。不寫入使用者的 CUIX 檔案, 解除安裝後不留痕跡。
    /// </summary>
    internal static class RibbonHost
    {
        private static bool _hooked, _idle, _waiting;
        private static string _lang;        // 目前索引標籤使用的語言和主題
        private static bool _dark;

        internal static void Apply(LayoutSettings s)
        {
            Lang.Use(s.Language);
            if (!_hooked)
            {
                _hooked = true;
                AcApp.SystemVariableChanged += (o, e) =>
                {
                    if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(e.Name, "COLORTHEME", StringComparison.OrdinalIgnoreCase)) Schedule();
                };
            }
            Schedule();
        }

        private static void Schedule()
        {
            if (_idle) return;
            _idle = true;
            AcApp.Idle += OnIdle;
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            AcApp.Idle -= OnIdle;
            _idle = false;
            try
            {
                RibbonControl ribbon = ComponentManager.Ribbon;
                if (ribbon == null)
                {
                    // 功能區尚未建立(例如使用者關閉了功能區), 等它出現
                    if (!_waiting) { _waiting = true; ComponentManager.ItemInitialized += OnItem; }
                    return;
                }
                RibbonTab old = ribbon.FindTab(RibbonUi.TabId);
                bool dark = Convert.ToInt32(AcApp.GetSystemVariable("COLORTHEME")) == 0;   // 0 深色, 1 淺色
                if (old != null && _lang == Lang.Current && _dark == dark) return;
                bool active = old != null && old.IsActive;
                RibbonTab tab = RibbonUi.Build(name => new Send(name), dark);     // 先建立成功再移除舊的
                if (old != null) ribbon.Tabs.Remove(old);
                ribbon.Tabs.Add(tab);
                if (active) tab.IsActive = true;
                _lang = Lang.Current; _dark = dark;
            }
            catch (System.Exception ex)
            {
                // 功能區出錯時命令仍可從命令列使用
                System.Diagnostics.Trace.WriteLine(ex);
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    Lang.T("\nDimLayout 功能區建立失敗: ", "\nDimLayout 功能区创建失败: ", "\nDimLayout could not create its ribbon tab: ") + ex.Message);
            }
        }

        private static void OnItem(object sender, RibbonItemEventArgs e)
        {
            if (ComponentManager.Ribbon == null) return;
            ComponentManager.ItemInitialized -= OnItem;
            _waiting = false;
            Schedule();
        }

        /// <summary>按鈕等同在命令列輸入命令, 因此先選後執行、復原和重複命令的行為都相同。</summary>
        private sealed class Send : ICommand
        {
            private readonly string _name;
            public Send(string name) => _name = name;
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => true;
            public void Execute(object parameter)
            {
                Document doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                // 只有其他命令正在執行時才先取消; 空閒時送出 ESC 會清掉使用者已選中的標註
                string cancel = doc.Editor.IsQuiescent ? "" : "\x1B\x1B";
                doc.SendStringToExecute(cancel + _name + " ", true, false, true);
            }
        }
    }
}
