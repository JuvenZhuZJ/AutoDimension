using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Windows;
using DimLayout.Core;

namespace DimLayout.Commands
{
    /// <summary>功能區索引標籤的內容。只引用 AdWindows, 不引用 AutoCAD 主程式, 可以單獨顯示和檢查。</summary>
    public static class RibbonUi
    {
        public const string TabId = "DIMLAYOUT_TAB";

        // 圖示為 24x24 的向量路徑。顏色在深色和淺色主題下都看得清楚
        private const string Blue = "#3D8FE0", Red = "#E5533D", Green = "#3FA66B", Gray = "#8C96A3";
        private static readonly string[] IconCheck = { Gray, "M3,4 V15 M17,4 V9 M3,7 H17", Red, "M15,10 A4.5,4.5 0 1 1 14.99,10 M18.2,17.7 L22,21.5" };
        private static readonly string[] IconClear = { Gray, "M3,4 V20 M21,4 V20 M3,8 H21", Red, "M8,12 L16,20 M16,12 L8,20" };
        private static readonly string[] IconAuto = { Gray, "M3,3 V21 M21,3 V21", Blue, "M3,7 H21 M3,12 H21", Green, "M7,17.5 L10.5,21 L17,14.5" };
        private static readonly string[] IconAvoid = { Gray, "M2,18 H22 M12,21 V13", Blue, "M7,3 H17 V8 H7 Z M19,12 V6 M17,8 L19,5.5 L21,8" };
        private static readonly string[] IconArrange = { Gray, "M3,3 V21 M21,3 V21 M12,12 V21", Blue, "M3,6 H21 M3,15 H12 M12,15 H21" };
        private static readonly string[] IconAlign = { Gray, "M2,3 V21 M12,3 V21 M22,3 V21", Blue, "M2,12 H12 M12,12 H22" };
        private static readonly string[] IconSet = { Gray, "M3,6 H21 M3,12 H21 M3,18 H21", Blue, "M8,3.5 V8.5 M16,9.5 V14.5 M6,15.5 V20.5" };
        private static readonly string[] IconWatch = { Blue, "M20,12 A8,8 0 1 1 17,5.8 M17.5,1.8 V6.3 H13", Gray, "M12,8 V12 L15,14" };
        private static readonly string[] IconUpdate = { Green, "M12,3 V15 M7,10.5 L12,15.5 L17,10.5", Gray, "M3,16 V21 H21 V16" };

        /// <param name="command">由命令名稱取得按鈕的執行方式。</param>
        public static RibbonTab Build(Func<string, ICommand> command)
        {
            var tab = new RibbonTab { Title = Lang.T("標註排版", "标注排版", "DimLayout"), Id = TabId, Name = "DimLayout", KeyTip = "DL" };

            RibbonPanelSource p = Panel(tab, "CHECK", Lang.T("檢查", "检查", "Check"));
            p.Items.Add(Button(command, "DLCHECK", IconCheck, true, Lang.T("檢查\n重疊", "检查\n重叠", "Check\nOverlaps"),
                Lang.T("找出重疊的標註並逐個檢視, 不改動圖面。", "找出重叠的标注并逐个查看, 不改动图纸。", "Find overlapping dimensions and step through them. Does not change the drawing.")));
            p.Items.Add(Button(command, "DLCLEAR", IconClear, true, Lang.T("清除\n標記", "清除\n标记", "Clear\nMarks"),
                Lang.T("清除檢查留下的臨時標記。", "清除检查留下的临时标记。", "Remove the temporary highlight marks.")));

            p = Panel(tab, "LAYOUT", Lang.T("排版", "排版", "Layout"));
            p.Items.Add(Button(command, "DLAUTO", IconAuto, true, Lang.T("一鍵\n排版", "一键\n排版", "Auto\nLayout"),
                Lang.T("依次整理、對齊並避讓選中的標註。", "依次整理、对齐并避让选中的标注。", "Arrange, align and separate the selected dimensions in one step.")));
            var rows = new RibbonRowPanel();
            rows.Items.Add(Button(command, "DLAVOID", IconAvoid, false, Lang.T("避讓重疊", "避让重叠", "Avoid Overlaps"),
                Lang.T("只移動有重疊的標註, 改動最小。", "只移动有重叠的标注, 改动最小。", "Move only the dimensions that overlap something.")));
            rows.Items.Add(new RibbonRowBreak());
            rows.Items.Add(Button(command, "DLARRANGE", IconArrange, false, Lang.T("分排整理", "分排整理", "Arrange Rows"),
                Lang.T("小尺寸在內、總尺寸在外, 統一間距。", "小尺寸在内、总尺寸在外, 统一间距。", "Stack dimensions in evenly spaced rows, small sizes inside and overall sizes outside.")));
            rows.Items.Add(new RibbonRowBreak());
            rows.Items.Add(Button(command, "DLALIGN", IconAlign, false, Lang.T("對齊", "对齐", "Align"),
                Lang.T("把平行標註對齊到基準標註或拾取點。", "把平行标注对齐到基准标注或拾取点。", "Line up parallel dimensions with a reference dimension or a picked point.")));
            p.Items.Add(rows);

            p = Panel(tab, "SETTINGS", Lang.T("設定", "设置", "Settings"));
            p.Items.Add(Button(command, "DLSET", IconSet, true, Lang.T("設定", "设置", "Settings"),
                Lang.T("間距、障礙圖層、語言和更新方式。", "间距、障碍图层、语言和更新方式。", "Spacing, obstacle layers, language and updates.")));
            rows = new RibbonRowPanel();
            rows.Items.Add(Button(command, "DLWATCH", IconWatch, false, Lang.T("自動重排", "自动重排", "Auto Re-layout"),
                Lang.T("選擇圖面改動後是否自動重排標註。", "选择图纸改动后是否自动重排标注。", "Choose whether dimensions are re-laid out after the drawing changes.")));
            rows.Items.Add(new RibbonRowBreak());
            rows.Items.Add(Button(command, "DLUPDATE", IconUpdate, false, Lang.T("檢查更新", "检查更新", "Check for Updates"),
                Lang.T("立即檢查外掛的新版本。", "立即检查插件的新版本。", "Check for a new version of the add-in now.")));
            p.Items.Add(rows);
            return tab;
        }

        private static RibbonPanelSource Panel(RibbonTab tab, string id, string title)
        {
            var src = new RibbonPanelSource { Title = title, Id = TabId + "_" + id };
            tab.Panels.Add(new RibbonPanel { Source = src });
            return src;
        }

        private static RibbonButton Button(Func<string, ICommand> command, string name, string[] icon, bool large, string text, string help) =>
            new RibbonButton
            {
                Id = TabId + "_" + name, Name = name, Text = text, ShowText = true, ShowImage = true,
                Size = large ? RibbonItemSize.Large : RibbonItemSize.Standard,
                Orientation = large ? Orientation.Vertical : Orientation.Horizontal,
                Image = Draw(icon, 16), LargeImage = Draw(icon, 32), CommandHandler = command(name),
                ToolTip = new RibbonToolTip { Title = text.Replace("\n", Lang.Current == Lang.En ? " " : ""), Content = help, Command = name, IsHelpEnabled = false }
            };

        /// <summary>把路徑畫成點陣圖(兩倍解析度, 高 DPI 螢幕上仍清晰)。</summary>
        private static ImageSource Draw(string[] icon, int size)
        {
            var v = new DrawingVisual();
            using (DrawingContext dc = v.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(size / 24.0, size / 24.0));
                for (int i = 0; i < icon.Length; i += 2)
                {
                    var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(icon[i])), 2)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                    dc.DrawGeometry(null, pen, Geometry.Parse(icon[i + 1]));
                }
            }
            var bmp = new RenderTargetBitmap(size * 2, size * 2, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(v);
            bmp.Freeze();
            return bmp;
        }
    }
}
