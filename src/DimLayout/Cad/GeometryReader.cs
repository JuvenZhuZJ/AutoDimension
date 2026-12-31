using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>把 AutoCAD 图元转换成平面线段和旋转文字框。全程只读。</summary>
    internal sealed class GeometryReader
    {
        internal sealed class Shape
        {
            public readonly List<Seg> Segs = new List<Seg>();
            public readonly List<Obb> Texts = new List<Obb>();
        }

        private readonly Transaction _tr;
        private readonly Func<ObjectId, bool> _layerHidden;
        private readonly Dictionary<ObjectId, Shape> _blocks = new Dictionary<ObjectId, Shape>();
        /// <summary>未参与检测的图元类型及数量, 用于如实报告。</summary>
        public readonly SortedDictionary<string, int> Ignored = new SortedDictionary<string, int>();

        public GeometryReader(Transaction tr, Func<ObjectId, bool> layerHidden) { _tr = tr; _layerHidden = layerHidden; }

        public static V2 To2(Point3d p) => new V2(p.X, p.Y);

        public void Read(Entity e, Shape s, int depth = 0)
        {
            switch (e)
            {
                case MText mt: if (TryMText(mt, out Obb mb)) s.Texts.Add(mb); break;
                case AttributeDefinition ad when !ad.Constant || ad.Invisible: break; // 块定义中的属性不显示
                case DBText t: if (TryDBText(t, out Obb tb)) s.Texts.Add(tb); break;
                case Table tab: s.Texts.Add(ExtentsBox(tab)); break;     // Table 派生自 BlockReference, 必须先判断
                case BlockReference br: ReadBlock(br, s, depth); break;
                case Leader l:
                    for (int i = 1; i < l.NumVertices; i++) s.Segs.Add(new Seg(To2(l.VertexAt(i - 1)), To2(l.VertexAt(i))));
                    break;
                case MLeader ml: ReadExploded(ml, s, depth); break;
                case FeatureControlFrame _: s.Texts.Add(ExtentsBox(e)); break;
                case Solid so:
                    // Solid 的 2、3 号顶点是交叉排列的
                    AddLoop(s, so.GetPointAt(0), so.GetPointAt(1), so.GetPointAt(3), so.GetPointAt(2)); break;
                case Xline _:
                case Ray _:
                case Hatch _: Skip(e); break;       // 构造线、填充不作障碍物
                case DBPoint _:
                case Viewport _: break;
                case Line ln: s.Segs.Add(new Seg(To2(ln.StartPoint), To2(ln.EndPoint))); break;
                case Polyline pl: ReadPolyline(pl, s); break;
                case Curve c: ReadCurve(c, s); break;
                default: Skip(e); break;            // 三维实体、代理对象、图像等
            }
        }

        private void Skip(Entity e)
        {
            string n = e.GetRXClass().DxfName ?? e.GetType().Name;
            Ignored.TryGetValue(n, out int c); Ignored[n] = c + 1;
        }

        /// <summary>单个图元读取失败时跳过并计数, 不影响其他图元。</summary>
        public void ReadSafe(Entity e, Shape s, int depth = 0)
        {
            try { Read(e, s, depth); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { Skip(e); }
        }

        // ---------------- 文字 ----------------
        /// <summary>多行文字的实际范围: 由 ActualWidth/ActualHeight、对正方式和 Direction(WCS) 求出旋转后的框。</summary>
        public static bool TryMText(MText t, out Obb box)
        {
            box = default;
            double w = t.ActualWidth, h = t.ActualHeight;
            if (!(w > 1e-9 && h > 1e-9)) return false;
            V2 u = new V2(t.Direction.X, t.Direction.Y).Unit, v = t.Normal.Z < 0 ? -u.Perp : u.Perp;
            int a = (int)t.Attachment; // TopLeft=1 ... BottomRight=9, 先列后行
            if (a < 1 || a > 9) { box = ExtentsBox(t); return true; }
            int col = (a - 1) % 3, row = (a - 1) / 3;
            box = new Obb(To2(t.Location) + u * ((1 - col) * w / 2) + v * ((row - 1) * h / 2), u, w / 2, h / 2);
            return true;
        }

        /// <summary>单行文字: 在内存副本上转平, 取外框后再转回原角度。</summary>
        private static bool TryDBText(DBText t, out Obb box)
        {
            box = default;
            if (string.IsNullOrWhiteSpace(t.TextString)) return false;
            double rot = t.Normal.Z < 0 ? -t.Rotation : t.Rotation;
            using (var c = (DBText)t.Clone())
            {
                c.TransformBy(Matrix3d.Rotation(-rot, Vector3d.ZAxis, t.Position));
                Obb flat = ExtentsBox(c);
                box = new Obb(flat.C.RotateAbout(To2(t.Position), rot), new V2(1, 0).Rotate(rot), flat.HW, flat.HH);
            }
            return true;
        }

        public static Obb ExtentsBox(Entity e)
        {
            Extents3d x = e.GeometricExtents;
            return new Obb((To2(x.MinPoint) + To2(x.MaxPoint)) * 0.5, new V2(1, 0),
                Math.Max(1e-9, (x.MaxPoint.X - x.MinPoint.X) / 2), Math.Max(1e-9, (x.MaxPoint.Y - x.MinPoint.Y) / 2));
        }

        // ---------------- 曲线 ----------------
        private static void AddLoop(Shape s, params Point3d[] p)
        {
            for (int i = 0; i < p.Length; i++) s.Segs.Add(new Seg(To2(p[i]), To2(p[(i + 1) % p.Length])));
        }

        private static void ReadPolyline(Polyline pl, Shape s)
        {
            int n = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
            for (int i = 0; i < n; i++)
            {
                double b = pl.GetBulgeAt(i);
                int k = Math.Abs(b) < 1e-9 ? 1 : Geo.ArcSteps(4 * Math.Atan(b));
                Sample(pl, i, i + 1, k, s);
            }
        }

        private static void ReadCurve(Curve c, Shape s)
        {
            double a = c.StartParam, b = c.EndParam;
            if (!(b > a) || double.IsInfinity(b - a)) return;
            int n;
            if (c is Circle || c is Arc || c is Ellipse) n = Geo.ArcSteps(b - a);   // 参数即弧度
            else if (c is Polyline3d) n = (int)Math.Ceiling(b - a);
            else if (c is Polyline2d) n = 8 * (int)Math.Ceiling(b - a);
            else n = 100;                                                            // 样条等
            Sample(c, a, b, Math.Min(n, 20000), s);
        }

        private static void Sample(Curve c, double a, double b, int n, Shape s)
        {
            V2 prev = To2(c.GetPointAtParameter(a));
            for (int i = 1; i <= n; i++)
            {
                V2 p = To2(c.GetPointAtParameter(i == n ? b : a + (b - a) * i / n));
                s.Segs.Add(new Seg(prev, p));
                prev = p;
            }
        }

        // ---------------- 块和多重引线 ----------------
        /// <summary>在内存中求引线的显示图形, 不写入图纸, 不影响原对象。</summary>
        private void ReadExploded(Entity e, Shape s, int depth)
        {
            using (var parts = new DBObjectCollection())
            {
                e.Explode(parts);
                foreach (DBObject o in parts)
                    using (o)
                        if (o is Entity x && depth < 16) ReadSafe(x, s, depth + 1);
            }
        }

        private void ReadBlock(BlockReference br, Shape s, int depth)
        {
            if (depth >= 16) return;
            if (!_blocks.TryGetValue(br.BlockTableRecord, out Shape def))
            {
                // 每个块定义只解析一次, 重复插入时直接变换
                _blocks[br.BlockTableRecord] = def = new Shape();
                var btr = (BlockTableRecord)_tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                    if (_tr.GetObject(id, OpenMode.ForRead) is Entity e && e.Visible && !_layerHidden(e.LayerId))
                        ReadSafe(e, def, depth + 1);
            }
            Matrix3d m = br.BlockTransform;
            int rows = 1, cols = 1; double dy = 0, dx = 0;
            if (br is MInsertBlock mi)
            {
                rows = Math.Max(1, (int)mi.Rows); cols = Math.Max(1, (int)mi.Columns); dy = mi.RowSpacing; dx = mi.ColumnSpacing;
            }
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    // 阵列间距沿块的旋转方向, 不受比例影响
                    V2 off = new V2(c * dx, r * dy).Rotate(br.Rotation);
                    foreach (Seg g in def.Segs) s.Segs.Add(new Seg(Tx(m, g.A) + off, Tx(m, g.B) + off));
                    foreach (Obb o in def.Texts) s.Texts.Add(Tx(m, o).Move(off));
                }
            foreach (ObjectId id in br.AttributeCollection)
                if (_tr.GetObject(id, OpenMode.ForRead) is AttributeReference a && !a.Invisible && a.Visible && !_layerHidden(a.LayerId))
                    ReadSafe(a, s, depth + 1);
        }

        private static V2 Tx(Matrix3d m, V2 p) => To2(new Point3d(p.X, p.Y, 0).TransformBy(m));
        private static Obb Tx(Matrix3d m, Obb o)
        {
            V2 c = Tx(m, o.C), w = Tx(m, o.C + o.U * o.HW) - c, h = Tx(m, o.C + o.V * o.HH) - c;
            return new Obb(c, w, w.Length, Math.Abs(h.Dot(w.Unit.Perp)));
        }
    }
}
