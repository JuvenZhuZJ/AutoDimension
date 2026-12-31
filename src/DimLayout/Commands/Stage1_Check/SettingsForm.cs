using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DimLayout.Core;
using LayoutSettings = DimLayout.Core.LayoutSettings;

namespace DimLayout.Commands
{
    /// <summary>设置对话框。</summary>
    internal sealed class SettingsForm : Form
    {
        private readonly NumericUpDown _gap, _first, _row, _max, _iter, _scale;
        private readonly TextBox _layers = new TextBox { Dock = DockStyle.Fill };
        private readonly CheckedListBox _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        private readonly CheckBox _auto = new CheckBox { Text = "启动时自动检查并安装更新(每天一次), 更新源:", AutoSize = true };
        private readonly TextBox _source = new TextBox { Dock = DockStyle.Fill };
        private bool _syncing;
        public LayoutSettings Result { get; private set; }

        public SettingsForm(LayoutSettings s, IList<string> layers)
        {
            Text = "标注自动排版设置";
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(430, 620); MinimumSize = new Size(380, 520);

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            Controls.Add(t);

            _gap = Num(t, "文字间隙(图纸 mm)", s.TextGap, 0, 100, 2);
            _first = Num(t, "首排到图形距离(图纸 mm)", s.FirstRow, 0.1, 1000, 2);
            _row = Num(t, "排间距(图纸 mm)", s.RowSpacing, 0.1, 1000, 2);
            _max = Num(t, "最大移动距离(图纸 mm)", s.MaxMove, 0.1, 1000, 2);
            _iter = Num(t, "最多迭代次数", s.MaxIterations, 1, 100, 0);
            _scale = Num(t, "强制标注比例(0 = 自动取 DIMSCALE)", s.ScaleOverride, 0, 1000000, 3);

            Wide(t, new Label { AutoSize = true, Text = "参与避让的图层(逗号分隔, 支持 * ?, ~ 表示排除):" }, SizeType.AutoSize, 0);
            Wide(t, _layers, SizeType.AutoSize, 0);
            Wide(t, _list, SizeType.Percent, 100);
            foreach (string n in layers) _list.Items.Add(n);
            _layers.Text = s.ObstacleLayers;
            SyncList();
            _layers.TextChanged += (o, e) => SyncList();
            // ItemCheck 在状态改变之前触发, 因此延后读取
            _list.ItemCheck += (o, e) => { if (!_syncing && IsHandleCreated) BeginInvoke((Action)SyncText); };

            Wide(t, _auto, SizeType.AutoSize, 0);
            Wide(t, _source, SizeType.AutoSize, 0);
            _auto.Checked = s.AutoUpdate; _source.Text = s.UpdateSource;

            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
            var ok = new Button { Text = "确定", AutoSize = true };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            var reset = new Button { Text = "恢复默认", AutoSize = true };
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
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            int r = t.RowCount++;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, r);
            t.Controls.Add(n, 1, r);
            return n;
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
            _layers.Text = s.ObstacleLayers;
            _auto.Checked = s.AutoUpdate; _source.Text = s.UpdateSource;
        }

        private void SyncList()
        {
            _syncing = true;
            var tmp = new LayoutSettings { ObstacleLayers = _layers.Text };
            for (int i = 0; i < _list.Items.Count; i++) _list.SetItemChecked(i, tmp.LayerMatches((string)_list.Items[i]));
            _syncing = false;
        }
        /// <summary>勾选结果写成"全部, 排除未勾选", 其他图纸中的新图层默认仍参与避让。</summary>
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
                AutoUpdate = _auto.Checked, UpdateSource = _source.Text.Trim()
            };
            string err = s.Validate();
            if (err != null) { MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Result = s;
            DialogResult = DialogResult.OK;
        }
    }
}
