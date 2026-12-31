using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>把 AutoCAD 圖元轉換成平面線段和旋轉文字框。全程唯讀。</summary>
    internal sealed class GeometryReader
    {
        internal sealed class Shape
        {
            public readonly List<Seg> Segs = new List<Seg>();
            public readonly List<TextArea> Texts = new List<TextArea>();
            /// <summary>標註可能量到的特徵點: 端點、頂點、圓心、象限點。</summary>
            public readonly List<V2> Marks = new List<V2>();
        }

        private readonly TextColumns _columns = new TextColumns();
        private readonly Func<Transaction> _tr;
        private readonly Func<ObjectId, bool> _layerHidden;
        private readonly Dictionary<ObjectId, Shape> _blocks = new Dictionary<ObjectId, Shape>();
        /// <summary>未參與檢測的圖元類型及數量, 用於如實報告。</summary>
        public readonly SortedDictionary<string, int> Ignored = new SortedDictionary<string, int>();

        public GeometryReader(Func<Transaction> tr, Func<ObjectId, bool> layerHidden) { _tr = tr; _layerHidden = layerHidden; }

        public static V2 To2(Point3d p) => new V2(p.X, p.Y);

        public void Read(Entity e, Shape s, int depth = 0)
        {
            switch (e)
            {
                case MText mt: if (TryMText(mt, out Obb mb)) s.Texts.Add(new TextArea(mb, TextShape.Place(mb, _columns.Of(mt, mb), 0))); break;
                case AttributeDefinition ad when !ad.Constant || ad.Invisible: break; // 塊定義中的屬性不顯示
                case DBText t: if (TryDBText(t, out Obb tb)) s.Texts.Add(tb); break;
                case Table tab: s.Texts.Add(ExtentsBox(tab)); break;     // Table 派生自 BlockReference, 必須先判斷
                case BlockReference br: ReadBlock(br, s, depth); break;
                case Leader l:
                    for (int i = 1; i < l.NumVertices; i++) s.Segs.Add(new Seg(To2(l.VertexAt(i - 1)), To2(l.VertexAt(i))));
                    break;
                case MLeader ml: ReadExploded(ml, s, depth); break;
                case FeatureControlFrame _: s.Texts.Add(ExtentsBox(e)); break;
                case Solid so:
                    // Solid 的 2、3 號頂點是交叉排列的
                    AddLoop(s, so.GetPointAt(0), so.GetPointAt(1), so.GetPointAt(3), so.GetPointAt(2)); break;
                case Xline _:
                case Ray _:
                case Hatch _: Skip(e); break;       // 構造線、填充不作障礙物
                case DBPoint _:
                case Viewport _: break;
                case Line ln: s.Segs.Add(new Seg(To2(ln.StartPoint), To2(ln.EndPoint))); s.Marks.Add(To2(ln.StartPoint)); s.Marks.Add(To2(ln.EndPoint)); break;
                case Polyline pl: ReadPolyline(pl, s); break;
                case Curve c: ReadCurve(c, s); break;
                default: Skip(e); break;            // 三維實體、代理物件、影像等
            }
        }

        private void Skip(Entity e)
        {
            string n = e.GetRXClass().DxfName ?? e.GetType().Name;
            Ignored.TryGetValue(n, out int c); Ignored[n] = c + 1;
        }

        /// <summary>單個圖元讀取失敗時跳過並計數, 不影響其他圖元。</summary>
        public void ReadSafe(Entity e, Shape s, int depth = 0)
        {
            try { Read(e, s, depth); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { Skip(e); }
        }

        // ---------------- 文字 ----------------
        /// <summary>多行文字的實際範圍: 由 ActualWidth/ActualHeight、對正方式和 Direction(WCS) 求出旋轉後的框。</summary>
        public static bool TryMText(MText t, out Obb box)
        {
            box = default;
            double w = t.ActualWidth, h = t.ActualHeight;
            if (!(w > 1e-9 && h > 1e-9)) return false;
            V2 u = new V2(t.Direction.X, t.Direction.Y).Unit, v = t.Normal.Z < 0 ? -u.Perp : u.Perp;
            int a = (int)t.Attachment; // TopLeft=1 ... BottomRight=9, 先列後行
            if (a < 1 || a > 9) { box = ExtentsBox(t); return true; }
            int col = (a - 1) % 3, row = (a - 1) / 3;
            box = new Obb(To2(t.Location) + u * ((1 - col) * w / 2) + v * ((row - 1) * h / 2), u, w / 2, h / 2);
            return true;
        }

        /// <summary>單行文字: 在記憶體副本上轉平, 取外框後再轉回原角度。</summary>
        internal static bool TryDBText(DBText t, out Obb box)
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

        /// <summary>
        /// 圖元的外框, 用來判斷是否需要讀取內容, 必須包含 Read 得到的全部幾何。
        /// 不能確定時返回 Everywhere, 即總是讀取。
        /// </summary>
        public Box OuterBox(Entity e)
        {
            try
            {
                switch (e)
                {
                    case Line ln: return new Box(ln.StartPoint.X, ln.StartPoint.Y, ln.EndPoint.X, ln.EndPoint.Y);
                    case Xline _:
                    case Ray _:
                    case MInsertBlock _: return SceneLoader.Everywhere;
                    case Dimension _:
                    case MText _:
                    case DBText _:
                    case MLeader _:
                    case Leader _:
                    case FeatureControlFrame _:
                    case Table _:
                    {
                        Box t = ExtentsBox(e).Box;      // 註釋類再留一些餘量
                        return t.Inflate(0.25 * Math.Max(t.MaxX - t.MinX, t.MaxY - t.MinY));
                    }
                    case BlockReference br:
                    {
                        // 裁剪過的圖塊, 外框可能不包含被裁掉的部分, 而讀取時不考慮裁剪
                        if (!br.ExtensionDictionary.IsNull && ((DBDictionary)_tr().GetObject(br.ExtensionDictionary, OpenMode.ForRead)).Contains("ACAD_FILTER"))
                            return SceneLoader.Everywhere;
                        Box b = ExtentsBox(br).Box;
                        foreach (ObjectId id in br.AttributeCollection)
                            if (_tr().GetObject(id, OpenMode.ForRead) is AttributeReference a && !a.Invisible && a.Visible && !_layerHidden(a.LayerId))
                                b = b.Union(ExtentsBox(a).Box);
                        return Loose(b);
                    }
                    case Solid _:
                    case Curve _: return Loose(ExtentsBox(e).Box);
                    default: return SceneLoader.Everywhere;     // 填充、三維實體等: 讀取時只計數, 很快
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return SceneLoader.Everywhere; }
        }
        private static Box Loose(Box b) => b.Inflate(0.01 * Math.Max(b.MaxX - b.MinX, b.MaxY - b.MinY));

        // ---------------- 曲線 ----------------
        private static void AddLoop(Shape s, params Point3d[] p)
        {
            for (int i = 0; i < p.Length; i++) { s.Segs.Add(new Seg(To2(p[i]), To2(p[(i + 1) % p.Length]))); s.Marks.Add(To2(p[i])); }
        }

        private static void ReadPolyline(Polyline pl, Shape s)
        {
            for (int i = 0; i < pl.NumberOfVertices; i++) s.Marks.Add(To2(pl.GetPoint3dAt(i)));
            int n = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
            for (int i = 0; i < n; i++)
            {
                double b = pl.GetBulgeAt(i);
                int k = Math.Abs(b) < 1e-9 ? 1 : Geo.ArcSteps(4 * Math.Atan(b));
                Sample(pl, i, i + 1, k, s);
                if (k > 1 && pl.GetSegmentType(i) == SegmentType.Arc) s.Marks.Add(To2(pl.GetArcSegmentAt(i).Center));
            }
        }

        private static void ReadCurve(Curve c, Shape s)
        {
            double a = c.StartParam, b = c.EndParam;
            if (!(b > a) || double.IsInfinity(b - a)) return;
            if (c is Circle ci)
            {
                V2 o = To2(ci.Center); double r = ci.Radius;
                s.Marks.Add(o); s.Marks.Add(o + new V2(r, 0)); s.Marks.Add(o + new V2(0, r)); s.Marks.Add(o - new V2(r, 0)); s.Marks.Add(o - new V2(0, r));
            }
            else
            {
                if (c is Arc ar) s.Marks.Add(To2(ar.Center)); else if (c is Ellipse el) s.Marks.Add(To2(el.Center));
                s.Marks.Add(To2(c.StartPoint)); s.Marks.Add(To2(c.EndPoint));
                if (c is Polyline2d || c is Polyline3d)
                    for (int i = (int)Math.Ceiling(a); i <= b && i < 20000; i++) s.Marks.Add(To2(c.GetPointAtParameter(i)));
            }
            int n;
            if (c is Circle || c is Arc || c is Ellipse) n = Geo.ArcSteps(b - a);   // 引數即弧度
            else if (c is Polyline3d) n = (int)Math.Ceiling(b - a);
            else if (c is Polyline2d) n = 8 * (int)Math.Ceiling(b - a);
            else n = 100;                                                            // 樣條等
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

        // ---------------- 塊和多重引線 ----------------
        /// <summary>在記憶體中求引線的顯示圖形, 不寫入圖面, 不影響原物件。</summary>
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
                // 每個塊定義只解析一次, 重複插入時直接變換
                _blocks[br.BlockTableRecord] = def = new Shape();
                var btr = (BlockTableRecord)_tr().GetObject(br.BlockTableRecord, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                    if (_tr().GetObject(id, OpenMode.ForRead) is Entity e && e.Visible && !_layerHidden(e.LayerId))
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
                    // 陣列間距沿塊的旋轉方向, 不受比例影響
                    V2 off = new V2(c * dx, r * dy).Rotate(br.Rotation);
                    foreach (Seg g in def.Segs) s.Segs.Add(new Seg(Tx(m, g.A) + off, Tx(m, g.B) + off));
                    foreach (TextArea o in def.Texts) s.Texts.Add(new TextArea(Tx(m, o.Box).Move(off), o.Parts?.Select(p => Tx(m, p).Move(off)).ToArray()));
                    foreach (V2 p in def.Marks) s.Marks.Add(Tx(m, p) + off);
                }
            foreach (ObjectId id in br.AttributeCollection)
                if (_tr().GetObject(id, OpenMode.ForRead) is AttributeReference a && !a.Invisible && a.Visible && !_layerHidden(a.LayerId))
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
