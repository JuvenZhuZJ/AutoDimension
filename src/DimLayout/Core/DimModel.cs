using System;
using System.Collections.Generic;

namespace DimLayout.Core
{
    public enum DimKind { Linear, Angular, Radial, Ordinate, Other }

    /// <summary>DimLine=标注线主体; ExtLine=尺寸界线; Tail=箭头外侧尾线、引线等附属线。</summary>
    public enum LineKind { DimLine, ExtLine, Tail }

    public readonly struct DimSeg
    {
        public readonly Seg Seg; public readonly LineKind Kind;
        public DimSeg(Seg s, LineKind k) { Seg = s; Kind = k; }
    }

    /// <summary>Keep=不改 DIMTMOVE; Free=文字自由移动; Leader=文字移动并加引线。</summary>
    public enum TextMode { Keep, Free, Leader }

    public enum Strategy { SlideText, FlipSide, OffsetLine, Leader }

    /// <summary>
    /// 相对"原始位置"的绝对移动量(不是增量), 因此多轮迭代不会累积超过最大移动距离。
    /// Along: 沿标注线; Across: 垂直标注线, 只动文字; Offset: 整条标注线外移。
    /// </summary>
    public readonly struct Move
    {
        public readonly double Along, Across, Offset; public readonly TextMode Mode;
        public Move(double along, double across, double offset, TextMode mode)
        { Along = along; Across = across; Offset = offset; Mode = mode; }
        public double TextDistance => Math.Sqrt(Along * Along + Across * Across);
        public double Total => TextDistance + Math.Abs(Offset);
        public bool MovesText => TextDistance > 1e-9;
    }

    /// <summary>一个标注的平面几何模型, 不依赖 AutoCAD。实例视为只读。</summary>
    public sealed class DimModel
    {
        public int Index;
        public string Label = "";
        public DimKind Kind;
        public bool Target;             // 在用户选择范围内
        public bool Movable;            // 允许修改(在选择范围内、图层未锁定、类型受支持)
        public double Scale = 1;        // 图纸毫米 -> 图形单位
        public double TextHeight = 1;   // 字高(图形单位)
        public bool HasText;
        public Obb Text;
        public List<DimSeg> Lines = new List<DimSeg>();

        public V2 Dir = new V2(1, 0);   // 标注线方向(半径类为径向, 坐标类为引线末段方向)
        public V2 P1, P2;               // 两个测量点
        public V2 LinePt;               // 标注线定位点
        public V2 Center;               // 角度标注圆心
        public double Radius;           // 角度标注圆弧半径

        /// <summary>线性标注: 从测量点指向标注线的法向。</summary>
        public V2 Outward
        {
            get
            {
                V2 n = Dir.Perp;
                return (LinePt - (P1 + P2) * 0.5).Dot(n) < 0 ? -n : n;
            }
        }

        /// <summary>预测移动后文字中心的位移向量。</summary>
        public V2 TextShift(Move m)
        {
            if (Kind == DimKind.Angular)
            {
                V2 r = Text.C - Center; double rt = r.Length;
                if (rt < 1e-9) return default;
                return Center + (r.Unit * (rt + m.Across + m.Offset)).Rotate(m.Along / rt) - Text.C;
            }
            V2 s = Dir * m.Along + Dir.Perp * m.Across;
            return Kind == DimKind.Linear ? s + Outward * m.Offset : s;
        }

        /// <summary>
        /// 预测移动后的几何。只用于快速筛选候选位置;
        /// 实际结果以 AutoCAD 重新生成的标注图块为准(见 AvoidSolver)。
        /// </summary>
        public DimModel Simulate(Move m)
        {
            var r = (DimModel)MemberwiseClone();
            r.Lines = new List<DimSeg>(Lines.Count + 1);
            V2 shift = TextShift(m);
            r.Text = Text.Move(shift);

            if (Kind == DimKind.Angular)
            {
                double rt = (Text.C - Center).Length, ang = rt < 1e-9 ? 0 : m.Along / rt;
                // 文字原本与弧相切时, 滑动后会随弧转动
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

            V2 off = Kind == DimKind.Linear ? Outward * m.Offset : default;
            V2 n = Outward;
            foreach (DimSeg d in Lines)
            {
                if (m.Offset == 0 || Kind != DimKind.Linear) r.Lines.Add(d);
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
                // 文字滑出两尺寸界线之外时, 标注线会延长到文字下方, 预测时按尾线处理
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
            // 引线从标注线中点连到文字框边缘
            V2 d = r.Text.C - from; double len = d.Length;
            if (len < 1e-9) return;
            double stop = Math.Max(0, len - Math.Min(r.Text.HW / Math.Max(1e-9, Math.Abs(d.Unit.Dot(r.Text.U))),
                                                     r.Text.HH / Math.Max(1e-9, Math.Abs(d.Unit.Dot(r.Text.V)))));
            r.Lines.Add(new DimSeg(new Seg(from, from + d.Unit * stop), LineKind.Tail));
        }
        /// <summary>尺寸界线只移动靠外的端点, 靠近测量点的端点不动。</summary>
        private static DimSeg Extend(DimSeg d, Func<V2, double> level, Func<V2, V2> move)
        {
            return level(d.Seg.A) > level(d.Seg.B)
                ? new DimSeg(new Seg(move(d.Seg.A), d.Seg.B), d.Kind)
                : new DimSeg(new Seg(d.Seg.A, move(d.Seg.B)), d.Kind);
        }
    }

    /// <summary>障碍物: 图形、独立文字、引线。</summary>
    public sealed class Obstacle
    {
        public string Label = "";
        /// <summary>文字、引线等注释类; 求图形外边界时忽略。</summary>
        public bool IsAnnotation;
        public List<Seg> Segs = new List<Seg>();
        public List<Obb> Texts = new List<Obb>();
    }

    public sealed class Scene
    {
        public List<DimModel> Dims = new List<DimModel>();
        public List<Obstacle> Obstacles = new List<Obstacle>();
    }
}
