using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DimLayout.Core;
using LayoutSettings = DimLayout.Core.LayoutSettings;

namespace DimLayout.Commands
{
    /// <summary>設定對話方塊。</summary>
    internal sealed class SettingsForm : Form
    {
        private readonly NumericUpDown _gap, _first, _row, _max, _iter, _scale;
        private readonly TextBox _layers = new TextBox { Dock = DockStyle.Fill };
        private readonly CheckedListBox _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        private readonly CheckBox _auto = new CheckBox { Text = Lang.T("啟動時自動檢查並安裝更新(每天一次)", "启动时自动检查并安装更新(每天一次)", "Check for and install updates at startup (once a day)"), AutoSize = true };
        private readonly CheckBox _narrow = new CheckBox { Text = Lang.T("文字放不下時略微收窄全部標註文字(不小於 80%)", "文字放不下时略微收窄全部标注文字(不小于 80%)", "Narrow all dimension text slightly when it doesn't fit (80% or more)"), AutoSize = true };
        private readonly CheckBox _unify = new CheckBox { Text = Lang.T("部分標註已用上述樣式時, 詢問是否統一整張圖面", "部分标注已用上述样式时, 询问是否统一整张图纸", "Offer to unify the drawing when only some dimensions use that style"), AutoSize = true };
        private readonly string _source;    // 更新來源不在視窗中顯示, 儲存時原樣寫回
        private readonly ComboBox _lang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private static readonly string[] Codes = { Lang.Auto, Lang.Hant, Lang.Hans, Lang.En };
        private readonly ComboBox _watch = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ComboBox _small = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private bool _syncing;
        public LayoutSettings Result { get; private set; }

        public SettingsForm(LayoutSettings s, IList<string> layers, IList<string> styles)
        {
            Text = Lang.T("標註自動排版設定", "标注自动排版设置", "Dimension Layout Settings");
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(480, 760); MinimumSize = new Size(440, 560);

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            Controls.Add(t);

            _gap = Num(t, Lang.T("文字間隙(圖面 mm)", "文字间隙(图纸 mm)", "Text clearance (paper mm)"), s.TextGap, 0, 100, 2);
            _first = Num(t, Lang.T("首排到圖形距離(圖面 mm)", "首排到图形距离(图纸 mm)", "First row to geometry (paper mm)"), s.FirstRow, 0.1, 1000, 2);
            _row = Num(t, Lang.T("排間距(圖面 mm)", "排间距(图纸 mm)", "Row spacing (paper mm)"), s.RowSpacing, 0.1, 1000, 2);
            _max = Num(t, Lang.T("最大移動距離(圖面 mm)", "最大移动距离(图纸 mm)", "Maximum move distance (paper mm)"), s.MaxMove, 0.1, 1000, 2);
            _iter = Num(t, Lang.T("最多迭代次數", "最多迭代次数", "Maximum iterations"), s.MaxIterations, 1, 100, 0);
            _scale = Num(t, Lang.T("強制標註比例(0 = 自動取 DIMSCALE)", "强制标注比例(0 = 自动取 DIMSCALE)", "Force dimension scale (0 = use DIMSCALE)"), s.ScaleOverride, 0, 1000000, 3);

            _lang.Items.AddRange(new object[] { "Auto / 自動 / 自动", "繁體中文", "简体中文", "English" });
            _watch.Items.AddRange(new object[] { Lang.T("關閉", "关闭", "Off"), Lang.T("只避讓重疊", "只避让重叠", "Avoid overlaps"),
                Lang.T("整理並避讓", "整理并避让", "Arrange and avoid") });
            _small.Items.Add(Lang.T("(不切換)", "(不切换)", "(none)"));
            foreach (string n in styles) _small.Items.Add(n);
            // 其他圖面中選過的樣式在此圖面可能不存在, 仍保留在清單中, 以免儲存時遺失
            if (!string.IsNullOrEmpty(s.SmallStyle) && !styles.Contains(s.SmallStyle, StringComparer.OrdinalIgnoreCase)) _small.Items.Add(s.SmallStyle);
            PutLang(s);
            Wide(t, _narrow, SizeType.AutoSize, 0);
            Row(t, Lang.T("文字過大時改用的標註樣式", "文字过大时改用的标注样式", "Dimension style for oversized text"), _small);
            Wide(t, _unify, SizeType.AutoSize, 0);
            Row(t, Lang.T("圖面改動後自動重排標註", "图纸改动后自动重排标注", "Re-layout after drawing changes"), _watch);
            Row(t, Lang.T("介面語言", "界面语言", "Language"), _lang);

            Wide(t, new Label { AutoSize = true, Text = Lang.T("參與避讓的圖層(逗號分隔, 支援 * ?, ~ 表示排除):", "参与避让的图层(逗号分隔, 支持 * ?, ~ 表示排除):", "Obstacle layers (comma separated, * ? wildcards, ~ excludes):") }, SizeType.AutoSize, 0);
            Wide(t, _layers, SizeType.AutoSize, 0);
            Wide(t, _list, SizeType.Percent, 100);
            foreach (string n in layers) _list.Items.Add(n);
            _layers.Text = s.ObstacleLayers;
            SyncList();
            _layers.TextChanged += (o, e) => SyncList();
            // ItemCheck 在狀態改變之前觸發, 因此延後讀取
            _list.ItemCheck += (o, e) => { if (!_syncing && IsHandleCreated) BeginInvoke((Action)SyncText); };

            Wide(t, _auto, SizeType.AutoSize, 0);
            _auto.Checked = s.AutoUpdate; _source = s.UpdateSource;

            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
            var ok = new Button { Text = Lang.T("確定", "确定", "OK"), AutoSize = true };
            var cancel = new Button { Text = Lang.T("取消", "取消", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var reset = new Button { Text = Lang.T("恢復預設", "恢复默认", "Defaults"), AutoSize = true };
            ok.Click += (o, e) => Accept();
            reset.Click += (o, e) => Fill(new LayoutSettings());
            bar.Controls.AddRange(new Control[] { cancel, ok, reset });
            Wide(t, bar, SizeType.AutoSize, 0);
            AcceptButton = ok; CancelButton = cancel;
        }

        private static NumericUpDown Num(TableLayoutPanel t, string label, double v, double min, double max, int digits)
        {
            var n = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, DecimalPlaces = digits, Dock = DockStyle.Fill };
            Put(n, v);
            Row(t, label, n);
            return n;
        }
        private static void Row(TableLayoutPanel t, string label, Control c)
        {
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            int r = t.RowCount++;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
            t.Controls.Add(c, 1, r);
        }
        private void PutLang(LayoutSettings s)
        {
            _lang.SelectedIndex = Math.Max(0, Array.IndexOf(Codes, s.Language));
            _small.SelectedIndex = string.IsNullOrEmpty(s.SmallStyle) ? 0 : Math.Max(0, _small.FindStringExact(s.SmallStyle));
            _narrow.Checked = s.NarrowText; _unify.Checked = s.UnifyStyle;
            _watch.SelectedIndex = (int)s.AutoLayout;   // 選項順序與 AutoLayoutMode 相同
        }
        private static void Put(NumericUpDown n, double v) =>
            n.Value = Math.Max(n.Minimum, Math.Min(n.Maximum, (decimal)v));

        private static void Wide(TableLayoutPanel t, Control c, SizeType type, float size)
        {
            t.RowStyles.Add(new RowStyle(type, size));
            int r = t.RowCount++;
            t.Controls.Add(c, 0, r);
            t.SetColumnSpan(c, 2);
        }

        private void Fill(LayoutSettings s)
        {
            Put(_gap, s.TextGap); Put(_first, s.FirstRow); Put(_row, s.RowSpacing);
            Put(_max, s.MaxMove); Put(_iter, s.MaxIterations); Put(_scale, s.ScaleOverride);
            _layers.Text = s.ObstacleLayers; PutLang(s);
            _auto.Checked = s.AutoUpdate;
        }

        private void SyncList()
        {
            _syncing = true;
            var tmp = new LayoutSettings { ObstacleLayers = _layers.Text };
            for (int i = 0; i < _list.Items.Count; i++) _list.SetItemChecked(i, tmp.LayerMatches((string)_list.Items[i]));
            _syncing = false;
        }
        /// <summary>勾選結果寫成"全部, 排除未勾選", 其他圖面中的新圖層預設仍參與避讓。</summary>
        private void SyncText()
        {
            var off = Enumerable.Range(0, _list.Items.Count).Where(i => !_list.GetItemChecked(i)).Select(i => "~" + _list.Items[i]);
            _layers.Text = string.Join(",", new[] { "*" }.Concat(off));
        }

        private void Accept()
        {
            var s = new LayoutSettings
            {
                TextGap = (double)_gap.Value, FirstRow = (double)_first.Value, RowSpacing = (double)_row.Value,
                MaxMove = (double)_max.Value, MaxIterations = (int)_iter.Value, ScaleOverride = (double)_scale.Value,
                ObstacleLayers = _layers.Text.Trim(),
                NarrowText = _narrow.Checked, UnifyStyle = _unify.Checked,
                SmallStyle = _small.SelectedIndex > 0 ? (string)_small.SelectedItem : "",
                Language = Codes[_lang.SelectedIndex], AutoLayout = (AutoLayoutMode)_watch.SelectedIndex, AutoUpdate = _auto.Checked, UpdateSource = _source
            };
            string err = s.Validate();
            if (err != null) { MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Result = s;
            DialogResult = DialogResult.OK;
        }
    }
}
