using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Serialization;

namespace DimLayout.Core
{
    /// <summary>用户设置。距离均为图纸毫米, 使用时乘以各标注自己的比例。</summary>
    public sealed class LayoutSettings
    {
        public double TextGap = 1.0;        // 文字与其他对象的最小间隙
        public double FirstRow = 10.0;      // 第一排到图形的距离
        public double RowSpacing = 8.0;     // 各排间距
        public double MaxMove = 30.0;       // 最大移动距离
        public int MaxIterations = 10;      // 避让最多迭代轮数
        public double ScaleOverride = 0;    // 0=自动取标注比例; >0=强制使用该比例
        public string ObstacleLayers = "*"; // 参与避让的图层, 逗号分隔, 支持 * ?, ~ 前缀表示排除
        public bool AutoUpdate = true;      // 启动时在后台检查更新, 每天最多一次
        /// <summary>更新清单 update.xml 的位置: https 地址, 或本地/共享文件夹路径。</summary>
        public string UpdateSource = DefaultUpdateSource;
        public const string DefaultUpdateSource =
            "https://github.com/JuvenZhuZJ/AutoDimension/releases/latest/download/update.xml";

        /// <summary>返回错误信息; 合法时返回 null。</summary>
        public string Validate()
        {
            if (!(TextGap >= 0 && TextGap <= 100)) return "文字间隙应在 0 到 100 之间";
            if (!(FirstRow > 0 && FirstRow <= 1000)) return "首排距离应在 0 到 1000 之间";
            if (!(RowSpacing > 0 && RowSpacing <= 1000)) return "排间距应在 0 到 1000 之间";
            if (!(MaxMove > 0 && MaxMove <= 1000)) return "最大移动距离应在 0 到 1000 之间";
            if (MaxIterations < 1 || MaxIterations > 100) return "迭代次数应在 1 到 100 之间";
            if (!(ScaleOverride >= 0 && ScaleOverride <= 1e6)) return "强制比例应为 0(自动)或正数";
            if (string.IsNullOrWhiteSpace(ObstacleLayers)) return "图层不能为空, 全部图层请填 *";
            return null;
        }

        /// <summary>图层是否参与避让。</summary>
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
            return included || !hasInclude; // 只写排除项时, 其余图层都参与
        }

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DimLayout", "settings.xml");

        /// <summary>读取失败或内容非法时返回默认设置, 不抛异常。</summary>
        public static LayoutSettings Load(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path)) return new LayoutSettings();
                using (var r = new StreamReader(path))
                {
                    var s = (LayoutSettings)new XmlSerializer(typeof(LayoutSettings)).Deserialize(r);
                    return s != null && s.Validate() == null ? s : new LayoutSettings();
                }
            }
            catch (Exception) { return new LayoutSettings(); }
        }

        public void Save(string path = null)
        {
            path = path ?? DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var w = new StreamWriter(path))
                new XmlSerializer(typeof(LayoutSettings)).Serialize(w, this);
        }
    }
}
