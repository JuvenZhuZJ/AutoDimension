using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DimLayout.Core
{
    /// <summary>判斷文字相對尺寸是否過大, 以便建議改用較小的標註樣式。</summary>
    public static class TextFit
    {
        private static double Space(DimModel d) => Math.Abs((d.P1 - d.P2).Dot(d.Dir));
        private static double Need(DimModel d) => 2 * d.Text.Radius(d.Dir) + 0.2 * d.TextHeight;

        /// <summary>
        /// 文字在自己的兩條尺寸界線之間放不下的線性標註。
        /// 只有很短的尺寸放不下時返回空: 它們的文字本來就放在箭頭外側, 屬於正常圖面, 不必每次詢問。
        /// </summary>
        public static List<int> TooBig(IEnumerable<DimModel> dims)
        {
            List<DimModel> r = dims.Where(d => d.Movable && d.Kind == DimKind.Linear && d.HasText && Need(d) > Space(d)).ToList();
            return r.Any(d => Space(d) >= 0.7 * 2 * d.Text.Radius(d.Dir)) ? r.Select(d => d.Index).ToList() : new List<int>();
        }

        /// <summary>比較兩個標註顯示的內容是否相同: 忽略字高、對齊等格式碼和分數線的樣式, 不忽略數字、單位、字首字尾。</summary>
        public static bool SameText(string a, string b) => Plain(a) == Plain(b);
        private static string Plain(string s)
        {
            s = Regex.Replace(s ?? "", @"\\[ACHQTWfFp][^;\\]*;", "");
            s = Regex.Replace(s, @"\\S([^;^#/]*)[\^#/]([^;]*);", " $1/$2 ");
            return Regex.Replace(s.Replace("{", "").Replace("}", ""), @"\s+", " ").Trim();
        }
    }
}
