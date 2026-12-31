using System;
using System.Collections.Generic;

namespace DimLayout.Core
{
    public enum DimKind { Linear, Angular, Radial, Ordinate, Other }

    /// <summary>DimLine=標註線主體; ExtLine=尺寸界線; Tail=箭頭外側尾線、引線等附屬線。</summary>
    public enum LineKind { DimLine, ExtLine, Tail }

    public readonly struct DimSeg
    {
        public readonly Seg Seg; public readonly LineKind Kind;
        public DimSeg(Seg s, LineKind k) { Seg = s; Kind = k; }
    }

    /// <summary>Keep=不改 DIMTMOVE; Free=文字自由移動; Leader=文字移動並加引線; Reset=取消手動位置, 由 AutoCAD 按樣式擺放。</summary>
    public enum TextMode { Keep, Free, Leader, Reset }

    public enum Strategy { SlideText, FlipSide, OffsetLine, Leader, Turn }

    /// <summary>標註樣式規定的文字位置(DIMTAD)。Unknown 時按目前位置推斷。</summary>
    public enum TextPlace { Unknown, Centered, Above, Below, Outside }

    /// <summary>
    /// 相對"原始位置"的絕對移動量(不是增量), 因此多輪迭代不會累積超過最大移動距離。
    /// Along: 沿標註線; Across: 垂直標註線, 只動文字; Offset: 整條標註線外移。
    /// </summary>
    public readonly struct Move
    {
        public readonly double Along, Across, Offset, Turn; public readonly TextMode Mode;
        /// <param name="turn">直徑標註繞圓心轉動的角度(弧度)。</param>
        public Move(double along, double across, double offset, TextMode mode, double turn = 0)
        { Along = along; Across = across; Offset = offset; Mode = mode; Turn = turn; }
        public double TextDistance => Math.Sqrt(Along * Along + Across * Across);
        public double Total => TextDistance + Math.Abs(Offset);
        public bool MovesText => TextDistance > 1e-9;
    }

    /// <summary>一個標註的平面幾何模型, 不依賴 AutoCAD。例項視為唯讀。</summary>
    public sealed class DimModel
    {
        public int Index;
        public string Label = "";
        public DimKind Kind;
        public bool Target;             // 在使用者選擇範圍內
        public bool Movable;            // 允許修改(在選擇範圍內、圖層未鎖定、類型受支援)
        public double Scale = 1;        // 圖面毫米 -> 圖形單位
        public double TextHeight = 1;   // 字高(圖形單位)
        public bool HasText;
        public Obb Text;
        /// <summary>文字的實際輪廓, 相對 Text 的中心和方向(見 TextShape); null 表示整個框。</summary>
        public Box[] TextColumns;
        public List<DimSeg> Lines = new List<DimSeg>();

        public TextPlace TextPlace;     // 樣式規定的文字位置
        public double TextOffset;       // 樣式規定的文字與標註線間隙(圖形單位), 0=未知

        public V2 Dir = new V2(1, 0);   // 標註線方向(半徑類為徑向, 座標類為引線末段方向)
        public V2 P1, P2;               // 兩個測量點
        public V2 LinePt;               // 標註線定位點
        public V2 Center;               // 角度標註圓心; 半徑/直徑標註所在圓的圓心
        public double Radius;           // 角度標註圓弧半徑; 直徑標註所在圓的半徑(0=不可轉動)

        /// <summary>線性標註: 從測量點指向標註線的法向。</summary>
        public V2 Outward
        {
            get
            {
                V2 n = Dir.Perp;
                return (LinePt - (P1 + P2) * 0.5).Dot(n) < 0 ? -n : n;
            }
        }

        /// <summary>預測移動後文字中心的位移向量。</summary>
        public V2 TextShift(Move m)
        {
            if (Kind == DimKind.Angular)
            {
                V2 r = Text.C - Center; double rt = r.Length;
                if (rt < 1e-9) return default;
                return Center + (r.Unit * (rt + m.Across + m.Offset)).Rotate(m.Along / rt) - Text.C;
            }
            if (m.Turn != 0) return Text.C.RotateAbout(Center, m.Turn) - Text.C;
            V2 s = Dir * m.Along + Dir.Perp * m.Across;
            return Kind == DimKind.Linear ? s + Outward * m.Offset : s;
        }

        /// <summary>
        /// 預測移動後的幾何。只用於快速篩選候選位置;
        /// 實際結果以 AutoCAD 重新生成的標註圖塊為準(見 AvoidSolver)。
        /// </summary>
        public DimModel Simulate(Move m)
        {
            // Reset 之後 AutoCAD 會擺在哪裡無法預知, 以兩箭頭正中估計
            if (m.Mode == TextMode.Reset) m = new Move(Kind == DimKind.Linear && HasText ? ((P1 + P2) * 0.5 - Text.C).Dot(Dir) : 0, 0, m.Offset, TextMode.Keep);
            var r = (DimModel)MemberwiseClone();
            r.Lines = new List<DimSeg>(Lines.Count + 1);
            V2 shift = TextShift(m);
            r.Text = Text.Move(shift);

            if (Kind == DimKind.Angular)
            {
                double rt = (Text.C - Center).Length, ang = rt < 1e-9 ? 0 : m.Along / rt;
                // 文字原本與弧相切時, 滑動後會隨弧轉動
                if (Math.Abs(Text.U.Dot((Text.C - Center).Unit)) < 0.02)
                    r.Text = new Obb(r.Text.C, Text.U.Rotate(ang), Text.HW, Text.HH);
                double k = Radius > 1e-9 ? (Radius + m.Offset) / Radius : 1;
                foreach (DimSeg d in Lines)
                    r.Lines.Add(d.Kind == LineKind.ExtLine
                        ? Extend(d, V => (V - Center).Length, V => V + (V - Center).Unit * m.Offset)
                        : new DimSeg(new Seg(Center + (d.Seg.A - Center) * k, Center + (d.Seg.B - Center) * k), d.Kind));
                r.Radius = Radius + m.Offset;
                if (m.Mode == TextMode.Leader) AddLeader(r, Center + (Text.C - Center).Unit * r.Radius);
                return r;
            }

            if (m.Turn != 0)
            {
                foreach (DimSeg d in Lines) r.Lines.Add(new DimSeg(new Seg(d.Seg.A.RotateAbout(Center, m.Turn), d.Seg.B.RotateAbout(Center, m.Turn)), d.Kind));
                r.P1 = P1.RotateAbout(Center, m.Turn); r.P2 = P2.RotateAbout(Center, m.Turn); r.LinePt = LinePt.RotateAbout(Center, m.Turn);
                r.Dir = Dir.Rotate(m.Turn);
                if (Math.Abs(Text.U.Cross(Dir)) < 0.02) r.Text = new Obb(r.Text.C, Text.U.Rotate(m.Turn), Text.HW, Text.HH);   // 文字與引線平行時一起轉
                return r;
            }

            V2 off = Kind == DimKind.Linear ? Outward * m.Offset : default;
            V2 n = Outward;
            bool crossed = Kind == DimKind.Linear && (LinePt + off - (P1 + P2) * 0.5).Dot(n) < 0;    // 標註線移到測量點的另一側
            foreach (DimSeg d in Lines)
            {
                if (crossed && d.Kind == LineKind.ExtLine) r.Lines.Add(Mirror(d, n, off));
                else if (m.Offset == 0 || Kind != DimKind.Linear) r.Lines.Add(d);
                else if (d.Kind == LineKind.ExtLine) r.Lines.Add(Extend(d, V => V.Dot(n), V => V + off));
                else r.Lines.Add(new DimSeg(new Seg(d.Seg.A + off, d.Seg.B + off), d.Kind));
            }
            r.LinePt = LinePt + off;

            if (!m.MovesText) return r;
            if (Kind == DimKind.Ordinate)
            {
                r.Lines.Add(new DimSeg(new Seg(LinePt, LinePt + shift), LineKind.Tail));
            }
            else if (m.Mode == TextMode.Leader)
            {
                AddLeader(r, Kind == DimKind.Linear ? LineMid(r) : LinePt);
            }
            else if (m.Mode == TextMode.Keep && Kind == DimKind.Linear)
            {
                // 文字滑出兩尺寸界線之外時, 標註線會延長到文字下方, 預測時按尾線處理
                double a = P1.Dot(Dir), b = P2.Dot(Dir), lo = Math.Min(a, b), hi = Math.Max(a, b);
                double c = r.Text.C.Dot(Dir), rad = r.Text.Radius(Dir);
                V2 at = r.LinePt - Dir * r.LinePt.Dot(Dir);
                if (c > hi) r.Lines.Add(new DimSeg(new Seg(at + Dir * hi, at + Dir * (c + rad)), LineKind.Tail));
                else if (c < lo) r.Lines.Add(new DimSeg(new Seg(at + Dir * lo, at + Dir * (c - rad)), LineKind.Tail));
            }
            else if (Kind == DimKind.Radial)
            {
                r.Lines.Add(new DimSeg(new Seg(Text.C, r.Text.C), LineKind.Tail));
            }
            return r;
        }

        private static V2 LineMid(DimModel r)
        {
            double a = r.P1.Dot(r.Dir), b = r.P2.Dot(r.Dir);
            return r.LinePt + r.Dir * ((a + b) / 2 - r.LinePt.Dot(r.Dir));
        }
        private static void AddLeader(DimModel r, V2 from)
        {
            // 引線從標註線中點連到文字框邊緣
            V2 d = r.Text.C - from; double len = d.Length;
            if (len < 1e-9) return;
            double stop = Math.Max(0, len - Math.Min(r.Text.HW / Math.Max(1e-9, Math.Abs(d.Unit.Dot(r.Text.U))),
                                                     r.Text.HH / Math.Max(1e-9, Math.Abs(d.Unit.Dot(r.Text.V)))));
            r.Lines.Add(new DimSeg(new Seg(from, from + d.Unit * stop), LineKind.Tail));
        }
        /// <summary>標註線換到另一側時的尺寸界線: 與測量點的間隙和超出標註線的長度不變, 方向相反。</summary>
        private DimSeg Mirror(DimSeg d, V2 n, V2 off)
        {
            V2 a = d.Seg.A, b = d.Seg.B;
            if (a.Dot(n) > b.Dot(n)) (a, b) = (b, a);
            V2 p = Math.Abs((a - P1).Dot(Dir)) <= Math.Abs((a - P2).Dot(Dir)) ? P1 : P2;
            return new DimSeg(new Seg(a - n * (2 * (a - p).Dot(n)), b + off - n * (2 * (b - LinePt).Dot(n))), d.Kind);
        }
        /// <summary>尺寸界線只移動靠外的端點, 靠近測量點的端點不動。</summary>
        private static DimSeg Extend(DimSeg d, Func<V2, double> level, Func<V2, V2> move)
        {
            return level(d.Seg.A) > level(d.Seg.B)
                ? new DimSeg(new Seg(move(d.Seg.A), d.Seg.B), d.Kind)
                : new DimSeg(new Seg(d.Seg.A, move(d.Seg.B)), d.Kind);
        }
    }

    /// <summary>障礙物中的文字: 整個框, 以及實際輪廓(null 表示整個框)。</summary>
    public readonly struct TextArea
    {
        public readonly Obb Box; public readonly Obb[] Parts;
        public TextArea(Obb box, Obb[] parts) { Box = box; Parts = parts; }
        public static implicit operator TextArea(Obb box) => new TextArea(box, null);
    }

    /// <summary>障礙物: 圖形、獨立文字、引線。</summary>
    public sealed class Obstacle
    {
        public string Label = "";
        /// <summary>文字、引線等註釋類; 求圖形外邊界時忽略。</summary>
        public bool IsAnnotation;
        public List<Seg> Segs = new List<Seg>();
        public List<TextArea> Texts = new List<TextArea>();
    }

    public sealed class Scene
    {
        public List<DimModel> Dims = new List<DimModel>();
        public List<Obstacle> Obstacles = new List<Obstacle>();
    }
}
