using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>
    /// 唯一会修改标注的类。每次修改都在嵌套事务中进行:
    /// 改动 -> 重新生成图块 -> 核对不变量 -> 读取实际几何, 任何一步失败都只回滚这一个标注。
    /// 只写 DimLinePoint / ArcPoint / LeaderEndPoint / TextPosition / Dimtmove, 不碰测量点、文字内容和样式。
    /// </summary>
    internal sealed class DimEditor : IMoveApplier
    {
        /// <summary>修改前的位置参数。避让每次都从这里出发, 而不是在上次结果上累加。</summary>
        private sealed class Original
        {
            public Point3d Text, Place; public bool DefaultText; public int Tmove;
        }

        /// <summary>绝不允许改变的内容。</summary>
        private sealed class Invariant
        {
            private readonly double _measure; private readonly string _text; private readonly ObjectId _style;
            private readonly Point3d[] _pts;
            public Invariant(Dimension d)
            {
                _measure = d.Measurement; _text = d.DimensionText; _style = d.DimensionStyle; _pts = Points(d);
            }
            public bool Holds(Dimension d)
            {
                if (_text != d.DimensionText || _style != d.DimensionStyle) return false;
                if (Math.Abs(_measure - d.Measurement) > 1e-7 * Math.Max(1, Math.Abs(_measure))) return false;
                Point3d[] p = Points(d);
                for (int i = 0; i < p.Length; i++)
                    if (p[i].DistanceTo(_pts[i]) > 1e-6) return false;
                return true;
            }
            private static Point3d[] Points(Dimension d)
            {
                switch (d)
                {
                    case RotatedDimension r: return new[] { r.XLine1Point, r.XLine2Point };
                    case AlignedDimension a: return new[] { a.XLine1Point, a.XLine2Point };
                    case LineAngularDimension2 l: return new[] { l.XLine1Start, l.XLine1End, l.XLine2Start, l.XLine2End };
                    case Point3AngularDimension p: return new[] { p.CenterPoint, p.XLine1Point, p.XLine2Point };
                    case RadialDimension r: return new[] { r.Center, r.ChordPoint };
                    case DiametricDimension x: return new[] { x.ChordPoint, x.FarChordPoint };
                    case OrdinateDimension o: return new[] { o.Origin, o.DefiningPoint };
                    default: return new Point3d[0];
                }
            }
        }

        private readonly Database _db;
        private readonly CadScene _scene;
        private readonly Dictionary<int, Original> _orig = new Dictionary<int, Original>();
        private Transaction _nested;
        /// <summary>抛出异常或核对不通过的次数, 以及最近一次原因。</summary>
        public int Failures; public string LastError;

        public DimEditor(Database db, CadScene scene) { _db = db; _scene = scene; }

        // ---------------- 避让 ----------------
        public DimModel Apply(DimModel o, Move m)
        {
            return Edit(o.Index, d =>
            {
                Original org = OriginalOf(o.Index, d);
                V2 shift = o.TextShift(m);
                if (o.Kind == DimKind.Ordinate)
                {
                    ((OrdinateDimension)d).LeaderEndPoint = Add(org.Place, shift);
                    if (!org.DefaultText) d.TextPosition = Add(org.Text, shift);
                    return;
                }
                if (o.Kind == DimKind.Linear) SetPlace(d, Add(org.Place, o.Outward * m.Offset));
                else if (o.Kind == DimKind.Angular)
                    SetPlace(d, Add(org.Place, (GeometryReader.To2(org.Place) - o.Center).Unit * m.Offset));

                int tmove = m.Mode == TextMode.Free ? 2 : m.Mode == TextMode.Leader ? 1 : org.Tmove;
                if (d.Dimtmove != tmove) d.Dimtmove = tmove;    // 仅为该标注的替代值, 不改标注样式

                if (!m.MovesText && org.DefaultText) d.UsingDefaultTextPosition = true;
                else { d.UsingDefaultTextPosition = false; d.TextPosition = Add(org.Text, shift); }
            });
        }

        public void Accept() { _nested.Commit(); End(); }
        public void Reject() { _nested.Abort(); End(); }
        private void End() { _nested.Dispose(); _nested = null; }

        // ---------------- 对齐/整理 ----------------
        /// <summary>平移标注线。返回成功数量, 并把实际几何写回场景。</summary>
        public int ShiftLines(IEnumerable<LineShift> shifts, OverlapEngine engine, Action tick)
        {
            int n = 0;
            foreach (LineShift s in shifts)
            {
                tick();
                DimModel real = Edit(s.Dim, d =>
                {
                    Point3d text = d.TextPosition; bool def = d.UsingDefaultTextPosition;
                    SetPlace(d, Add(GetPlace(d), s.Delta));
                    if (!def)   // 手动放置过的文字跟随标注线一起平移
                    {
                        d.UsingDefaultTextPosition = false;
                        d.TextPosition = Add(text, s.Delta);
                    }
                });
                if (real == null) continue;
                Accept();
                engine.Replace(real);
                n++;
            }
            return n;
        }

        // ---------------- 公共 ----------------
        private DimModel Edit(int index, Action<Dimension> change)
        {
            _nested = _db.TransactionManager.StartTransaction();
            try
            {
                var d = (Dimension)_nested.GetObject(_scene.Ids[index], OpenMode.ForWrite);
                var inv = new Invariant(d);
                change(d);
                d.RecomputeDimensionBlock(true);
                if (!inv.Holds(d)) throw new InvalidOperationException("测量值或测量点发生变化, 已还原");
                DimModel real = _scene.Reader.Read(_nested, d, index);
                if (real == null) throw new InvalidOperationException("无法读取更新后的标注图块");
                real.Target = _scene.Scene.Dims[index].Target;
                real.Movable = _scene.Scene.Dims[index].Movable;
                return real;
            }
            catch (Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is InvalidOperationException)
            {
                Failures++; LastError = ex.Message;
                Reject();
                return null;
            }
        }

        private Original OriginalOf(int i, Dimension d)
        {
            if (!_orig.TryGetValue(i, out Original o))
                _orig[i] = o = new Original { Text = d.TextPosition, DefaultText = d.UsingDefaultTextPosition, Tmove = d.Dimtmove, Place = GetPlace(d) };
            return o;
        }
        private static Point3d Add(Point3d p, V2 v) => new Point3d(p.X + v.X, p.Y + v.Y, p.Z);

        private static Point3d GetPlace(Dimension d)
        {
            switch (d)
            {
                case RotatedDimension r: return r.DimLinePoint;
                case AlignedDimension a: return a.DimLinePoint;
                case LineAngularDimension2 l: return l.ArcPoint;
                case Point3AngularDimension p: return p.ArcPoint;
                case OrdinateDimension o: return o.LeaderEndPoint;
                default: return d.TextPosition;
            }
        }
        private static void SetPlace(Dimension d, Point3d p)
        {
            if (p.IsEqualTo(GetPlace(d))) return;
            switch (d)
            {
                case RotatedDimension r: r.DimLinePoint = p; break;
                case AlignedDimension a: a.DimLinePoint = p; break;
                case LineAngularDimension2 l: l.ArcPoint = p; break;
                case Point3AngularDimension q: q.ArcPoint = p; break;
            }
        }
    }
}
