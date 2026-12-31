using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Serialization;

namespace DimLayout.Core
{
    /// <summary>使用者設定。距離均為圖面毫米, 使用時乘以各標註自己的比例。</summary>
    public sealed class LayoutSettings
    {
        private const int CurrentVersion = 3;
        public int Version;                 // 儲存時寫入; 舊檔案沒有這一項
        public double TextGap = 1.0;        // 文字與其他物件的最小間隙
        public double FirstRow = 6.0;       // 第一排到圖形的距離
        public double RowSpacing = 5.0;     // 各排間距
        public double MaxMove = 30.0;       // 最大移動距離
        public int MaxIterations = 10;      // 避讓最多迭代輪數
        public double ScaleOverride = 0;    // 0=自動取標註比例; >0=強制使用該比例
        public string ObstacleLayers = "*"; // 參與避讓的圖層, 逗號分隔, 支援 * ?, ~ 字首表示排除
        public bool NarrowText = true;      // 文字放不下時, 先把選中標註的文字收窄到同一字寬(最多到 80%), 仍放不下才建議換樣式
        public bool UnifyStyle = true;      // 選中的標註混用多個樣式時, 詢問是否統一
        public string SmallStyle = "";      // 文字過大時可切換的標註樣式名稱, 空=不切換
        public string Language = Lang.Auto; // 介面語言: auto / zh-Hant / zh-Hans / en
        public AutoLayoutMode AutoLayout = AutoLayoutMode.Off; // 圖面改動後自動重排標註
        public bool AutoUpdate = true;      // 啟動時在背景檢查更新, 每天最多一次
        /// <summary>更新清單 update.xml 的位置: https 地址, 或本機/共享資料夾路徑。</summary>
        public string UpdateSource = DefaultUpdateSource;
        public const string DefaultUpdateSource =
            "https://github.com/JuvenZhuZJ/AutoDimension/releases/latest/download/update.xml";

        /// <summary>返回錯誤訊息; 合法時返回 null。</summary>
        public string Validate()
        {
            if (!(TextGap >= 0 && TextGap <= 100)) return Lang.T("文字間隙應在 0 到 100 之間", "文字间隙应在 0 到 100 之间", "Text clearance must be between 0 and 100");
            if (!(FirstRow > 0 && FirstRow <= 1000)) return Lang.T("首排距離應在 0 到 1000 之間", "首排距离应在 0 到 1000 之间", "First row distance must be between 0 and 1000");
            if (!(RowSpacing > 0 && RowSpacing <= 1000)) return Lang.T("排間距應在 0 到 1000 之間", "排间距应在 0 到 1000 之间", "Row spacing must be between 0 and 1000");
            if (!(MaxMove > 0 && MaxMove <= 1000)) return Lang.T("最大移動距離應在 0 到 1000 之間", "最大移动距离应在 0 到 1000 之间", "Maximum move distance must be between 0 and 1000");
            if (MaxIterations < 1 || MaxIterations > 100) return Lang.T("迭代次數應在 1 到 100 之間", "迭代次数应在 1 到 100 之间", "Iterations must be between 1 and 100");
            if (!(ScaleOverride >= 0 && ScaleOverride <= 1e6)) return Lang.T("強制比例應為 0(自動)或正數", "强制比例应为 0(自动)或正数", "Forced scale must be 0 (automatic) or positive");
            if (string.IsNullOrWhiteSpace(ObstacleLayers)) return Lang.T("圖層不能為空, 全部圖層請填 *", "图层不能为空, 全部图层请填 *", "Layers cannot be empty; use * for all layers");
            return null;
        }

        private const double NominalText = 2.5, MinText = 1.5, MaxText = 5;

        /// <summary>
        /// 圖面毫米換算成圖形單位的比例。預設取標註比例; 但按它換算後字高不像正常的圖面字高時
        /// (英制圖面, 或 DIMSCALE=1 而直接把字高設得很大), 改為以字高相當於 2.5 mm 推算,
        /// 否則間距和搜尋距離會遠小於文字, 什麼也避不開。
        /// </summary>
        public double ScaleFor(double dimScale, double textHeight)
        {
            if (ScaleOverride > 0) return ScaleOverride;
            double paper = textHeight / dimScale;
            return paper >= MinText && paper <= MaxText ? dimScale : textHeight / NominalText;
        }

        /// <summary>圖層是否參與避讓。</summary>
        public bool LayerMatches(string layer)
        {
            bool included = false, hasInclude = false;
            foreach (string raw in ObstacleLayers.Split(','))
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                bool exclude = p[0] == '~';
                if (exclude) p = p.Substring(1); else hasInclude = true;
                string rx = "^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                if (!Regex.IsMatch(layer, rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                if (exclude) return false;
                included = true;
            }
            return included || !hasInclude; // 只寫排除項時, 其餘圖層都參與
        }

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DimLayout", "settings.xml");

        /// <summary>讀取失敗或內容非法時返回預設設定, 不拋例外。</summary>
        public static LayoutSettings Load(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path)) return new LayoutSettings();
                using (var r = new StreamReader(path))
                {
                    var s = (LayoutSettings)new XmlSerializer(typeof(LayoutSettings)).Deserialize(r);
                    if (s == null || s.Validate() != null) return new LayoutSettings();
                    // 1.2.3 及以前的預設值偏大; 使用者沒有改過時換成新的預設值
                    if (s.Version < 2 && s.FirstRow == 10 && s.RowSpacing == 8) { var d = new LayoutSettings(); s.FirstRow = d.FirstRow; s.RowSpacing = d.RowSpacing; }
                    // 1.3.1 預設關閉並寫進檔案, 與使用者自己關閉的無法區分, 因此統一開啟一次; 之後再關閉會保留
                    if (s.Version < 3) s.NarrowText = true;
                    return s;
                }
            }
            catch (Exception) { return new LayoutSettings(); }
        }

        public void Save(string path = null)
        {
            path = path ?? DefaultPath;
            Version = CurrentVersion;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var w = new StreamWriter(path))
                new XmlSerializer(typeof(LayoutSettings)).Serialize(w, this);
        }
    }
}
