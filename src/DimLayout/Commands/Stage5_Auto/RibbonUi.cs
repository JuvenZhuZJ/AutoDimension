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

        // 圖示依 AutoCAD 內建圖示的畫法: 細線對齊像素, 淡色填充, 一種藍色強調, 並隨深色/淺色主題換色。
        // 每三項為一筆: 顏色角色, 線寬(0 表示填充), 路徑。角色: 線 Line, 淡填充 Soft, 藍 Blue, 淡藍 Pale, 黃 Bolt
        private const string Line = "L", Soft = "S", Blue = "B", Pale = "P", Bolt = "Y";
        private static readonly string[] IconCheck = {
            Line, "1", "M3.5,3 V20 M27.5,3 V12", Line, "1", "M4,7.5 H27", Line, "0", "M4,7.5 L9,5.5 V9.5 Z M27,7.5 L22,5.5 V9.5 Z",
            Soft, "0", "M7,12 H15 V17 H7 Z", Line, "1", "M7.5,12.5 H14.5 V16.5 H7.5 Z",
            Pale, "0", "M26.5,19 A6.5,6.5 0 1 1 13.5,19 A6.5,6.5 0 1 1 26.5,19 Z", Blue, "1.5", "M26.5,19 A6.5,6.5 0 1 1 13.5,19 A6.5,6.5 0 1 1 26.5,19 Z", Blue, "3", "M25.2,24.2 L29,28" };
        private static readonly string[] IconClear = {
            Line, "1", "M3.5,3 V20 M27.5,3 V12", Line, "1", "M4,7.5 H27", Line, "0", "M4,7.5 L9,5.5 V9.5 Z M27,7.5 L22,5.5 V9.5 Z",
            Pale, "0", "M10.5,22.5 L20.5,12.5 L28.5,20.5 L20.5,28.5 H16.5 Z", Blue, "0", "M15.5,17.5 L20.5,12.5 L28.5,20.5 L23.5,25.5 Z",
            Blue, "1", "M10.5,22.5 L20.5,12.5 L28.5,20.5 L20.5,28.5 H16.5 Z", Line, "1", "M7,28.5 H29" };
        private static readonly string[] IconAuto = {
            Soft, "0", "M3,21 H28 V29 H3 Z", Line, "1", "M3.5,21.5 H27.5 V28.5 H3.5 Z", Line, "1", "M3.5,2 V19 M27.5,2 V19 M15.5,10 V19",
            Blue, "1", "M4,5.5 H27 M4,13.5 H27", Blue, "0", "M4,5.5 L8,3.5 V7.5 Z M27,5.5 L23,3.5 V7.5 Z M4,13.5 L7,12 V15 Z M15,13.5 L12,12 V15 Z M16,13.5 L19,12 V15 Z M27,13.5 L24,12 V15 Z",
            Bolt, "0", "M24,14 L17,23.5 H21.5 L19,31 L29,20.5 H24 L27.5,14 Z" };
        private static readonly string[] IconAvoid = {
            Line, "1", "M1.5,8 V15 M14.5,8 V15 M2,11.5 H14", Line, "0", "M2,11.5 L4.5,10 V13 Z M14,11.5 L11.5,10 V13 Z",
            Pale, "0", "M5,1 H13 V6 H5 Z", Blue, "1", "M5.5,1.5 H12.5 V5.5 H5.5 Z M8,11 L9,6" };
        private static readonly string[] IconArrange = {
            Line, "1", "M1.5,1 V15 M14.5,1 V15 M8.5,8 V15", Blue, "1", "M2,4.5 H14 M2,11.5 H14",
            Blue, "0", "M2,4.5 L4.5,3 V6 Z M14,4.5 L11.5,3 V6 Z M2,11.5 L4.5,10 V13 Z M14,11.5 L11.5,10 V13 Z" };
        private static readonly string[] IconAlign = {
Line, "1", "M1.5,6 V15 M8.5,6 V15 M14.5,6 V15", Blue, "1", "M0,11.5 H16", Pale, "0", "M3,3 H7 V8 H3 Z M10,3 H13 V8 H10 Z", Blue, "1", "M3.5,3.5 H6.5 V7.5 H3.5 Z M10.5,3.5 H12.5 V7.5 H10.5 Z" };
        private static readonly string[] IconSet = {
            Soft, "0", "M13.10,6.64 L13.64,3.01 L18.36,3.01 L18.90,6.64 L20.57,7.33 L23.51,5.15 L26.85,8.49 L24.67,11.43 L25.36,13.10 L28.99,13.64 L28.99,18.36 L25.36,18.90 L24.67,20.57 L26.85,23.51 L23.51,26.85 L20.57,24.67 L18.90,25.36 L18.36,28.99 L13.64,28.99 L13.10,25.36 L11.43,24.67 L8.49,26.85 L5.15,23.51 L7.33,20.57 L6.64,18.90 L3.01,18.36 L3.01,13.64 L6.64,13.10 L7.33,11.43 L5.15,8.49 L8.49,5.15 L11.43,7.33 Z", Line, "1", "M13.10,6.64 L13.64,3.01 L18.36,3.01 L18.90,6.64 L20.57,7.33 L23.51,5.15 L26.85,8.49 L24.67,11.43 L25.36,13.10 L28.99,13.64 L28.99,18.36 L25.36,18.90 L24.67,20.57 L26.85,23.51 L23.51,26.85 L20.57,24.67 L18.90,25.36 L18.36,28.99 L13.64,28.99 L13.10,25.36 L11.43,24.67 L8.49,26.85 L5.15,23.51 L7.33,20.57 L6.64,18.90 L3.01,18.36 L3.01,13.64 L6.64,13.10 L7.33,11.43 L5.15,8.49 L8.49,5.15 L11.43,7.33 Z", Pale, "0", "M20.5,16 A4.5,4.5 0 1 1 11.5,16 A4.5,4.5 0 1 1 20.5,16 Z", Blue, "1.5", "M20.5,16 A4.5,4.5 0 1 1 11.5,16 A4.5,4.5 0 1 1 20.5,16 Z" };
        private static readonly string[] IconWatch = {
            Line, "1", "M9.5,10 V22 M22.5,10 V22 M10,16.5 H22", Line, "0", "M10,16.5 L13.5,14.5 V18.5 Z M22,16.5 L18.5,14.5 V18.5 Z",
            Blue, "2", "M4,14 A12.2,12.2 0 0 1 25.5,8.2 M28,18 A12.2,12.2 0 0 1 6.5,23.8", Blue, "0", "M28.5,3.5 V11.5 H20.5 Z M3.5,28.5 V20.5 H11.5 Z" };
        private static readonly string[] IconUpdate = {
            Soft, "0", "M3,20 H9 V24 H23 V20 H29 V29 H3 Z", Line, "1", "M3.5,20.5 H8.5 V24.5 H23.5 V20.5 H28.5 V28.5 H3.5 Z",
            Pale, "0", "M12.5,3.5 H19.5 V12.5 H24.5 L16,21 L7.5,12.5 H12.5 Z", Blue, "1", "M12.5,3.5 H19.5 V12.5 H24.5 L16,21 L7.5,12.5 H12.5 Z" };

        private static string ColorOf(string role, bool dark)
        {
            switch (role)
            {
                case Line: return dark ? "#D8DCE1" : "#4B5159";
                case Soft: return dark ? "#38D8DCE1" : "#284B5159";
                case Blue: return dark ? "#5DB4F0" : "#0A73B7";
                case Pale: return dark ? "#405DB4F0" : "#300A73B7";
                default: return dark ? "#FFC83D" : "#E59A00";
            }
        }

        /// <param name="command">由命令名稱取得按鈕的執行方式。</param>
        /// <param name="dark">AutoCAD 是否使用深色主題。</param>
        public static RibbonTab Build(Func<string, ICommand> command, bool dark)
        {
            var tab = new RibbonTab { Title = Lang.T("標註排版", "标注排版", "DimLayout"), Id = TabId, Name = "DimLayout", KeyTip = "DL" };

            RibbonPanelSource p = Panel(tab, "CHECK", Lang.T("檢查", "检查", "Check"));
            p.Items.Add(Button(command, dark, "DLCHECK", IconCheck, true, Lang.T("檢查\n重疊", "检查\n重叠", "Check\nOverlaps"),
                Lang.T("找出重疊的標註並逐個檢視, 不改動圖面。", "找出重叠的标注并逐个查看, 不改动图纸。", "Find overlapping dimensions and step through them. Does not change the drawing.")));
            p.Items.Add(Button(command, dark, "DLCLEAR", IconClear, true, Lang.T("清除\n標記", "清除\n标记", "Clear\nMarks"),
                Lang.T("清除檢查留下的臨時標記。", "清除检查留下的临时标记。", "Remove the temporary highlight marks.")));

            p = Panel(tab, "LAYOUT", Lang.T("排版", "排版", "Layout"));
            p.Items.Add(Button(command, dark, "DLAUTO", IconAuto, true, Lang.T("一鍵\n排版", "一键\n排版", "Auto\nLayout"),
                Lang.T("依次整理、對齊並避讓選中的標註。", "依次整理、对齐并避让选中的标注。", "Arrange, align and separate the selected dimensions in one step.")));
            var rows = new RibbonRowPanel();
            rows.Items.Add(Button(command, dark, "DLAVOID", IconAvoid, false, Lang.T("避讓重疊", "避让重叠", "Avoid Overlaps"),
                Lang.T("只移動有重疊的標註, 改動最小。", "只移动有重叠的标注, 改动最小。", "Move only the dimensions that overlap something.")));
            rows.Items.Add(new RibbonRowBreak());
            rows.Items.Add(Button(command, dark, "DLARRANGE", IconArrange, false, Lang.T("分排整理", "分排整理", "Arrange Rows"),
                Lang.T("小尺寸在內、總尺寸在外, 統一間距。", "小尺寸在内、总尺寸在外, 统一间距。", "Stack dimensions in evenly spaced rows, small sizes inside and overall sizes outside.")));
            rows.Items.Add(new RibbonRowBreak());
            rows.Items.Add(Button(command, dark, "DLALIGN", IconAlign, false, Lang.T("對齊", "对齐", "Align"),
                Lang.T("把平行標註對齊到基準標註或拾取點。", "把平行标注对齐到基准标注或拾取点。", "Line up parallel dimensions with a reference dimension or a picked point.")));
            p.Items.Add(rows);
            p.Items.Add(Button(command, dark, "DLFOLLOW", IconWatch, true, Lang.T("自動\n重排", "自动\n重排", "Auto\nRe-layout"),
                Lang.T("移動細部之後, 把它的標註移到同樣的位置。只在按下時執行。", "移动细部之后, 把它的标注移到同样的位置。只在按下时执行。", "After you move a detail, move its dimensions along with it. Runs only when you click it.")));

            p = Panel(tab, "SETTINGS", Lang.T("設定", "设置", "Settings"));
            p.Items.Add(Button(command, dark, "DLSET", IconSet, true, Lang.T("設定", "设置", "Settings"),
                Lang.T("間距、障礙圖層、語言和更新方式。", "间距、障碍图层、语言和更新方式。", "Spacing, obstacle layers, language and updates.")));
            p.Items.Add(Button(command, dark, "DLUPDATE", IconUpdate, true, Lang.T("更新", "更新", "Update"),
                Lang.T("檢查並安裝外掛的新版本, 重新啟動 AutoCAD 後生效。", "检查并安装插件的新版本, 重启 AutoCAD 后生效。", "Check for a new version and install it. It takes effect after AutoCAD restarts.")));
            return tab;
        }

        private static RibbonPanelSource Panel(RibbonTab tab, string id, string title)
        {
            var src = new RibbonPanelSource { Title = title, Id = TabId + "_" + id };
            tab.Panels.Add(new RibbonPanel { Source = src });
            return src;
        }

        private static RibbonButton Button(Func<string, ICommand> command, bool dark, string name, string[] icon, bool large, string text, string help) =>
            new RibbonButton
            {
                Id = TabId + "_" + name, Name = name, Text = text, ShowText = true, ShowImage = true,
                Size = large ? RibbonItemSize.Large : RibbonItemSize.Standard,
                Orientation = large ? Orientation.Vertical : Orientation.Horizontal,
                Image = Draw(icon, 16, dark), LargeImage = Draw(icon, 32, dark), CommandHandler = command(name),
                ToolTip = new RibbonToolTip { Title = text.Replace("\n", Lang.Current == Lang.En ? " " : ""), Content = help, Command = name, IsHelpEnabled = false }
            };

        /// <summary>把路徑畫成點陣圖(兩倍解析度, 高 DPI 螢幕上仍清晰)。</summary>
        private static ImageSource Draw(string[] icon, int size, bool dark)
        {
            // 小按鈕的圖示按 16x16 設計, 大按鈕按 32x32 設計, 各自在原尺寸下線條才會落在像素上
            double grid = icon == IconAvoid || icon == IconArrange || icon == IconAlign ? 16 : 32;
            var v = new DrawingVisual();
            using (DrawingContext dc = v.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(size / grid, size / grid));
                for (int i = 0; i < icon.Length; i += 3)
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ColorOf(icon[i], dark)));
                    double w = double.Parse(icon[i + 1], System.Globalization.CultureInfo.InvariantCulture);
                    dc.DrawGeometry(w == 0 ? brush : null, w == 0 ? null : new Pen(brush, w), Geometry.Parse(icon[i + 2]));
                }
            }
            var bmp = new RenderTargetBitmap(size * 2, size * 2, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(v);
            bmp.Freeze();
            return bmp;
        }
    }
}
