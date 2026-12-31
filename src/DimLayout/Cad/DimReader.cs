using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>从标注引用的匿名图块(*D)读取文字框和各线条, 生成 DimModel。</summary>
    internal sealed class DimReader
    {
        private readonly LayoutSettings _set;
        private readonly double _annoFactor;

        public DimReader(Database db, LayoutSettings set)
        {
            _set = set;
            // DIMSCALE=0(注释性或按布局缩放)时, 模型空间使用当前注释比例
            _annoFactor = 1;
            if (db.TileMode)
            {
                double k = db.Cannoscale?.Scale ?? 1;   // 图纸单位/图形单位, 1:20 为 0.05
                if (k > 1e-12) _annoFactor = 1 / k;
            }
        }

        public double ScaleOf(Dimension d)
        {
            if (_set.ScaleOverride > 0) return _set.ScaleOverride;
            return d.Dimscale > 1e-9 ? d.Dimscale : _annoFactor;
        }

        public static bool IsSupported(Dimension d) =>
            d is RotatedDimension || d is AlignedDimension || d is LineAngularDimension2 || d is Point3AngularDimension
            || d is RadialDimension || d is DiametricDimension || d is OrdinateDimension;

        /// <summary>读取失败(没有图块、不在 XY 平面等)时返回 null。</summary>
        public DimModel Read(Transaction tr, Dimension d, int index)
        {
            if (d.DimBlockId.IsNull || Math.Abs(d.Normal.Z) < 0.9999) return null;
            var m = new DimModel { Index = index, Label = "标注[" + d.Handle + "]", Scale = ScaleOf(d) };
            m.TextHeight = Math.Max(1e-6, d.Dimtxt * m.Scale);

            // 图块内坐标为 WCS; 被复制的标注可能共用图块并带有 DimBlockPosition 偏移
            Vector3d shift = d.DimBlockPosition.GetAsVector();
            var btr = (BlockTableRecord)tr.GetObject(d.DimBlockId, OpenMode.ForRead);
            var lines = new List<Seg>(); var arcs = new List<Arc>(); var shape = new GeometryReader.Shape();
            foreach (ObjectId id in btr)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || !e.Visible) continue;
                if (e is MText mt)
                {
                    if (!GeometryReader.TryMText(mt, out Obb o)) continue;
                    // 一般只有一个文字对象; 若有多个, 取面积最大的
                    if (m.HasText && o.HW * o.HH <= m.Text.HW * m.Text.HH) continue;
                    m.Text = o; m.HasText = true;
                    if (mt.TextHeight > 1e-9) m.TextHeight = mt.TextHeight;
                }
                else if (e is Line ln) lines.Add(new Seg(GeometryReader.To2(ln.StartPoint), GeometryReader.To2(ln.EndPoint)));
                else if (e is Arc a) arcs.Add(a);
                else if (e is Polyline pl)
                    for (int i = 1; i < pl.NumberOfVertices; i++)
                        lines.Add(new Seg(GeometryReader.To2(pl.GetPoint3dAt(i - 1)), GeometryReader.To2(pl.GetPoint3dAt(i))));
                // 箭头(Solid 或块参照)、定义点不参与判断
            }

            V2 off = BlockOffset(d, m, new V2(shift.X, shift.Y));
            if (off.Length > 0)
            {
                m.Text = m.Text.Move(off);
                for (int i = 0; i < lines.Count; i++) lines[i] = new Seg(lines[i].A + off, lines[i].B + off);
            }
            // DIMGAP 为负时文字带边框, 边框线不是标注线
            if (m.HasText && d.Dimgap < 0)
            {
                Obb frame = m.Text.Inflate(2.2 * -d.Dimgap * m.Scale + 0.1 * m.TextHeight);
                lines.RemoveAll(s => Inside(frame, s.A) && Inside(frame, s.B));
            }
            Classify(d, m, lines, arcs, off);
            return m;
        }

        /// <summary>有偏移时, 以 TextPosition(文字中心)为准判断图块坐标是否需要平移。</summary>
        private static V2 BlockOffset(Dimension d, DimModel m, V2 shift)
        {
            if (shift.Length < 1e-9 || !m.HasText) return default;
            V2 want = GeometryReader.To2(d.TextPosition);
            return (m.Text.C + shift - want).Length < (m.Text.C - want).Length ? shift : default;
        }

        private static bool Inside(Obb o, V2 p) =>
            Math.Abs((p - o.C).Dot(o.U)) <= o.HW && Math.Abs((p - o.C).Dot(o.V)) <= o.HH;

        private static void Classify(Dimension d, DimModel m, List<Seg> lines, List<Arc> arcs, V2 off)
        {
            switch (d)
            {
                case RotatedDimension r:
                    double a = r.Rotation;
                    V2 dir = new V2(r.Normal.Z < 0 ? -Math.Cos(a) : Math.Cos(a), Math.Sin(a));
                    Linear(m, lines, dir, r.XLine1Point, r.XLine2Point, r.DimLinePoint, r.Oblique);
                    return;
                case AlignedDimension al:
                    V2 v = GeometryReader.To2(al.XLine2Point) - GeometryReader.To2(al.XLine1Point);
                    if (v.Length < 1e-9) break;
                    Linear(m, lines, v.Unit, al.XLine1Point, al.XLine2Point, al.DimLinePoint, al.Oblique);
                    return;
                case RadialDimension rd:
                    Radial(m, lines, GeometryReader.To2(rd.Center), GeometryReader.To2(rd.ChordPoint)); return;
                case DiametricDimension dd:
                    Radial(m, lines, GeometryReader.To2(dd.FarChordPoint), GeometryReader.To2(dd.ChordPoint)); return;
                case OrdinateDimension o:
                    Ordinate(m, lines, GeometryReader.To2(o.LeaderEndPoint)); return;
                case LineAngularDimension2 _:
                case Point3AngularDimension _:
                    if (arcs.Count == 0) break;
                    m.Kind = DimKind.Angular;
                    m.Center = GeometryReader.To2(arcs[0].Center) + off;
                    m.Radius = arcs[0].Radius;
                    foreach (Arc arc in arcs) AddArc(m, arc, off, LineKind.DimLine);
                    foreach (Seg s in lines)
                    {
                        // 指向圆心的是尺寸界线, 其余是引线等
                        V2 u = (s.B - s.A).Unit;
                        bool radial = Math.Abs(u.Cross(s.Mid - m.Center)) < 0.02 * Math.Max(m.Radius, 1e-9);
                        m.Lines.Add(new DimSeg(s, radial ? LineKind.ExtLine : LineKind.Tail));
                    }
                    return;
            }
            // 弧长、折弯半径等: 只作为障碍物
            m.Kind = DimKind.Other;
            foreach (Seg s in lines) m.Lines.Add(new DimSeg(s, LineKind.Tail));
            foreach (Arc arc in arcs) AddArc(m, arc, off, LineKind.Tail);
        }

        private static void AddArc(DimModel m, Arc arc, V2 off, LineKind k)
        {
            double a = arc.StartParam, b = arc.EndParam; int n = Geo.ArcSteps(b - a);
            V2 prev = GeometryReader.To2(arc.GetPointAtParameter(a)) + off;
            for (int i = 1; i <= n; i++)
            {
                V2 p = GeometryReader.To2(arc.GetPointAtParameter(a + (b - a) * i / n)) + off;
                m.Lines.Add(new DimSeg(new Seg(prev, p), k));
                prev = p;
            }
        }

        private static void Linear(DimModel m, List<Seg> lines, V2 dir, Point3d p1, Point3d p2, Point3d lp, double oblique)
        {
            m.Kind = DimKind.Linear; m.Dir = dir;
            m.P1 = GeometryReader.To2(p1); m.P2 = GeometryReader.To2(p2); m.LinePt = GeometryReader.To2(lp);
            double a = m.P1.Dot(dir), b = m.P2.Dot(dir), lo = Math.Min(a, b), hi = Math.Max(a, b);
            bool skew = Math.Abs(oblique) > 1e-6;
            foreach (Seg s in lines)
            {
                if (s.Length < 1e-9) continue;
                V2 u = (s.B - s.A).Unit;
                if (Math.Abs(u.Cross(dir)) >= 0.01)
                {
                    // 垂直于标注线的是尺寸界线; 斜线是引线(界线倾斜时无法区分, 一律当作界线)
                    m.Lines.Add(new DimSeg(s, skew || Math.Abs(u.Dot(dir)) < 0.01 ? LineKind.ExtLine : LineKind.Tail));
                    continue;
                }
                if (skew) { m.Lines.Add(new DimSeg(s, LineKind.DimLine)); continue; }
                // 两界线之间为标注线主体, 外侧(外置箭头的尾线)另行归类
                double t0 = s.A.Dot(dir), t1 = s.B.Dot(dir);
                V2 origin = s.A - dir * t0;
                double x0 = Math.Min(t0, t1), x1 = Math.Max(t0, t1);
                Piece(m, origin, dir, x0, Math.Min(x1, lo), LineKind.Tail);
                Piece(m, origin, dir, Math.Max(x0, lo), Math.Min(x1, hi), LineKind.DimLine);
                Piece(m, origin, dir, Math.Max(x0, hi), x1, LineKind.Tail);
            }
        }
        private static void Piece(DimModel m, V2 o, V2 dir, double a, double b, LineKind k)
        {
            if (b - a > 1e-6) m.Lines.Add(new DimSeg(new Seg(o + dir * a, o + dir * b), k));
        }

        private static void Radial(DimModel m, List<Seg> lines, V2 from, V2 chord)
        {
            m.Kind = DimKind.Radial; m.P1 = from; m.P2 = m.LinePt = chord; m.Dir = (chord - from).Unit;
            foreach (Seg s in lines)
            {
                bool along = Math.Abs((s.B - s.A).Unit.Cross(m.Dir)) < 0.01 && Math.Abs((s.Mid - chord).Cross(m.Dir)) < 0.1 * m.TextHeight;
                m.Lines.Add(new DimSeg(s, along ? LineKind.DimLine : LineKind.Tail));
            }
        }

        private static void Ordinate(DimModel m, List<Seg> lines, V2 end)
        {
            m.Kind = DimKind.Ordinate; m.LinePt = m.P1 = m.P2 = end;
            // 引线末段(离引线端点最近的线段)的方向就是坐标轴方向
            double best = double.MaxValue;
            foreach (Seg s in lines)
            {
                m.Lines.Add(new DimSeg(s, LineKind.DimLine));
                if (s.Length < 1e-9) continue;
                double a = (s.A - end).Length, b = (s.B - end).Length;
                if (Math.Min(a, b) >= best) continue;
                best = Math.Min(a, b);
                m.Dir = a < b ? (s.A - s.B).Unit : (s.B - s.A).Unit;
            }
        }
    }
}
