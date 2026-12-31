using System;
using System.Globalization;

namespace DimLayout.Core
{
    /// <summary>介面語言。每條訊息在使用處同時寫出三種文字, 缺少任何一種都無法編譯。</summary>
    public static class Lang
    {
        public const string Auto = "auto", Hant = "zh-Hant", Hans = "zh-Hans", En = "en";
        private static volatile string _cur = Resolve(Auto, CultureInfo.CurrentUICulture.Name);
        public static string Current => _cur;

        /// <summary>套用設定中的語言; auto 或無法識別的值跟隨系統介面語言。</summary>
        public static void Use(string setting) => _cur = Resolve(setting, CultureInfo.CurrentUICulture.Name);

        public static string Resolve(string setting, string culture)
        {
            if (setting == Hant || setting == Hans || setting == En) return setting;
            string c = culture ?? "";
            if (!c.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return En;
            foreach (string t in new[] { "Hant", "TW", "HK", "MO" })
                if (c.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return Hant;
            return Hans;
        }

        public static string T(string hant, string hans, string en) => _cur == En ? en : _cur == Hans ? hans : hant;
    }
}
