using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DimLayout.Core
{
    /// <summary>TooBig=有文字放不下; Mixed=圖面中已有標註使用較小樣式, 但其他標註還沒有。</summary>
    public enum SwitchReason { None, TooBig, Mixed }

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

        /// <summary>可用的字寬百分比, 從寬到窄; 不低於 80%。</summary>
        public static readonly int[] Widths = { 100, 95, 90, 85, 80 };

        /// <summary>
        /// 所有標註共用的字寬百分比: 取能讓最多文字放進自己兩條尺寸界線之間的最寬的一檔。
        /// 收窄沒有幫助時返回 100。很短的尺寸不計入, 它們的文字本來就在箭頭外側。
        /// </summary>
        /// <param name="dims">標註和它目前的字寬百分比。</param>
        public static int CommonWidth(IEnumerable<(DimModel dim, int now)> dims)
        {
            var need = new int[Widths.Length];
            foreach (var (d, now) in dims)
            {
                if (d.Kind != DimKind.Linear || !d.HasText) continue;
                double w = 2 * Math.Abs(d.Text.U.Dot(d.Dir)) * d.Text.HW * 100 / now, h = 2 * Math.Abs(d.Text.V.Dot(d.Dir)) * d.Text.HH;
                if (Space(d) < 0.7 * (w + h)) continue;
                for (int k = 0; k < Widths.Length; k++)
                    if (w * Widths[k] / 100 + h + 0.2 * d.TextHeight > Space(d)) need[k]++;
            }
            return Widths[Array.IndexOf(need, need.Min())];
        }

        private static readonly Regex Suffix = new Regex(@"^(.+)_DL(95|90|85|80)$");
        /// <summary>收窄用的文字樣式名稱, 例如 Standard_DL90; 100 返回原樣式。</summary>
        public static string StyleName(string name, int width) => width == 100 ? BaseStyle(name, out _) : BaseStyle(name, out _) + "_DL" + width;
        /// <summary>由收窄樣式的名稱還原出原樣式名稱和百分比。</summary>
        public static string BaseStyle(string name, out int width)
        {
            Match m = Suffix.Match(name);
            width = m.Success ? int.Parse(m.Groups[2].Value) : 100;
            return m.Success ? m.Groups[1].Value : name;
        }

        /// <summary>一張圖面只用一個標註樣式, 因此要麼全部切換, 要麼都不切換。</summary>
        /// <param name="bigInOther">文字放不下且還不是較小樣式的標註數。</param>
        /// <param name="inSmall">整張圖面中已是較小樣式的標註數。</param>
        /// <param name="inOther">整張圖面中其他樣式的標註數。</param>
        /// <param name="unify">沒有文字放不下時, 是否仍要統一混用的樣式。</param>
        public static SwitchReason Reason(int bigInOther, int inSmall, int inOther, bool unify) =>
            bigInOther > 0 ? SwitchReason.TooBig : unify && inSmall > 0 && inOther > 0 ? SwitchReason.Mixed : SwitchReason.None;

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
