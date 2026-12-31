using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DimLayout.Core;

namespace DimLayout.Cad
{
    /// <summary>
    /// 唯一會修改標註的類。每次修改都在巢狀交易中進行:
    /// 改動 -> 重新生成圖塊 -> 核對不變量 -> 讀取實際幾何, 任何一步失敗都只復原這一個標註。
    /// 除 Translate(整個標註跟隨圖形平移)以外, 排版只寫 DimLinePoint / ArcPoint / LeaderEndPoint / TextPosition / Dimtmove(直徑標註另寫兩個弦點), 不碰文字內容和樣式;
    /// 只有 SwitchAll 會更換標註樣式, 且必須先經使用者同意。
    /// </summary>
    internal sealed class DimEditor : IMoveApplier
    {
        /// <summary>修改前的位置參數。避讓每次都從這裡出發, 而不是在上次結果上累加。</summary>
        private sealed class Original
        {
            public Point3d Text, Place, Chord, Far; public bool DefaultText; public int Tmove;
        }

        /// <summary>絕不允許改變的內容。</summary>
        private sealed class Invariant
        {
            private readonly double _measure; private readonly string _text; private readonly ObjectId _style;
            private readonly Point3d[] _pts;
            public Invariant(Dimension d)
            {
                _measure = d.Measurement; _text = d.DimensionText; _style = d.DimensionStyle; _pts = Points(d);
            }
            public bool Holds(Dimension d, ObjectId? newStyle = null, V2 shift = default)
            {
                if (_text != d.DimensionText || (newStyle ?? _style) != d.DimensionStyle) return false;
                if (Math.Abs(_measure - d.Measurement) > 1e-7 * Math.Max(1, Math.Abs(_measure))) return false;
                Point3d[] p = Points(d);
                for (int i = 0; i < p.Length; i++)
                    if (p[i].DistanceTo(Add(_pts[i], shift)) > 1e-6) return false;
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
                    // 轉動時弦點在圓上移動, 圓心不變; 半徑/直徑由測量值核對
                    case RadialDimension r: return new[] { r.Center };
                    case DiametricDimension x: return new[] { x.ChordPoint + (x.FarChordPoint - x.ChordPoint) / 2 };
                    case OrdinateDimension o: return new[] { o.Origin, o.DefiningPoint };
                    default: return new Point3d[0];
                }
            }
        }

        private readonly Database _db;
        private readonly CadScene _scene;
        private readonly Dictionary<int, Original> _orig = new Dictionary<int, Original>();
        private Transaction _nested;
        /// <summary>拋出例外或核對不通過的次數, 以及最近一次原因。</summary>
        public int Failures; public string LastError;

        public DimEditor(Database db, CadScene scene) { _db = db; _scene = scene; }

        // ---------------- 避讓 ----------------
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
                if (o.Kind == DimKind.Radial) Turn(d, org, o.Center, m.Turn);
                if (o.Kind == DimKind.Linear) SetPlace(d, Add(org.Place, o.Outward * m.Offset));
                else if (o.Kind == DimKind.Angular)
                    SetPlace(d, Add(org.Place, (GeometryReader.To2(org.Place) - o.Center).Unit * m.Offset));

                int tmove = m.Mode == TextMode.Free ? 2 : m.Mode == TextMode.Leader ? 1 : org.Tmove;
                if (d.Dimtmove != tmove) d.Dimtmove = tmove;    // 僅為該標註的替代值, 不改標註樣式

                if (m.Mode == TextMode.Reset || (!m.MovesText && org.DefaultText)) d.UsingDefaultTextPosition = true;
                else { d.UsingDefaultTextPosition = false; d.TextPosition = Add(org.Text, shift); }
            });
        }

        public void Accept() { using (Perf.Redraw.Time()) { _nested.Commit(); End(); } }
        public void Reject() { using (Perf.Redraw.Time()) { _nested.Abort(); End(); } }
        public void Rebase() => _orig.Clear();
        private void End() { _nested.Dispose(); _nested = null; }

        // ---------------- 對齊/整理 ----------------
        /// <summary>平移標註線。返回成功數量, 並把實際幾何寫回場景。</summary>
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
                    if (!def)   // 手動放置過的文字跟隨標註線一起平移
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

        // ---------------- 更換樣式 ----------------
        /// <summary>
        /// 把給定的標註全部換成同一個樣式。任何一個不能換(顯示的數值會改變等), 或放不下的文字沒有變小時, 全部還原,
        /// 因為選中的標註應只有一個樣式。返回不能換的原因和數量, 空表示全部成功。
        /// </summary>
        public static SortedDictionary<string, int> SwitchAll(Session s, IEnumerable<ObjectId> dims, ICollection<int> tooBig, ObjectId style)
        {
            var failed = new SortedDictionary<string, int>();
            void Fail(string why) { failed.TryGetValue(why, out int n); failed[why] = n + 1; }
            using (Perf.Redraw.Time())
            using (Transaction tr = s.Db.TransactionManager.StartTransaction())
            {
                var rec = (DimStyleTableRecord)tr.GetObject(style, OpenMode.ForRead);
                foreach (ObjectId id in dims)
                {
                    s.Tick();
                    try
                    {
                        // 鎖定圖層上的也一併更換(使用者已同意), 圖層保持鎖定
                        var d = (Dimension)tr.GetObject(id, OpenMode.ForWrite, false, true);
                        var inv = new Invariant(d);
                        string shown = d.FormatMeasurement(d.Measurement, d.DimensionText);
                        SetStyle(d, style, rec);
                        if (!TextFit.SameText(shown, d.FormatMeasurement(d.Measurement, d.DimensionText)))
                        { Fail(Lang.T("新樣式會改變顯示的尺寸(單位或精度不同)", "新样式会改变显示的尺寸(单位或精度不同)", "the new style would change the value shown (different units or precision)")); continue; }
                        d.RecomputeDimensionBlock(true);
                        if (!inv.Holds(d, style)) Fail(Lang.T("測量值或測量點會改變", "测量值或测量点会改变", "the measurement or a definition point would change"));
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception ex) { Fail(ex.Message); }
                }
                if (failed.Count == 0)
                    foreach (int i in tooBig)
                    {
                        DimModel real = s.Scene.Reader.Read(tr, (Dimension)tr.GetObject(s.Scene.Ids[i], OpenMode.ForRead), i);
                        if (real == null || real.TextHeight >= s.Scene.Scene.Dims[i].TextHeight * 0.999)
                            Fail(Lang.T("新樣式的文字並不比原來小", "新样式的文字并不比原来小", "the new style's text is not smaller"));
                    }
                if (failed.Count == 0) tr.Commit(); else tr.Abort();
            }
            return failed;
        }

        /// <summary>只替換這個標註的文字樣式(DIMTXSTY 替代值), 標註樣式和文字內容不變。失敗時還原並返回 false。</summary>
        public static bool SetTextStyle(Session s, ObjectId id, ObjectId textStyle)
        {
            using (Perf.Redraw.Time())
            using (Transaction tr = s.Db.TransactionManager.StartTransaction())
            {
                try
                {
                    var d = (Dimension)tr.GetObject(id, OpenMode.ForWrite, false, true);    // 是否處理鎖定圖層由呼叫者決定
                    var inv = new Invariant(d);
                    string shown = d.FormatMeasurement(d.Measurement, d.DimensionText);
                    d.TextStyleId = textStyle;
                    d.RecomputeDimensionBlock(true);
                    if (inv.Holds(d) && TextFit.SameText(shown, d.FormatMeasurement(d.Measurement, d.DimensionText))) { tr.Commit(); return true; }
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
                tr.Abort();
                return false;
            }
        }

        /// <summary>整個標註平移, 測量點隨之移動, 數值、文字和樣式不變。失敗時還原並返回 false。</summary>
        public static bool Translate(Session s, ObjectId id, V2 off)
        {
            using (Perf.Redraw.Time())
            using (Transaction tr = s.Db.TransactionManager.StartTransaction())
            {
                try
                {
                    var d = (Dimension)tr.GetObject(id, OpenMode.ForWrite);
                    var inv = new Invariant(d);
                    d.TransformBy(Matrix3d.Displacement(new Vector3d(off.X, off.Y, 0)));
                    d.RecomputeDimensionBlock(true);
                    if (inv.Holds(d, null, off)) { tr.Commit(); return true; }
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
                tr.Abort();
                return false;
            }
        }

        /// <summary>標註量在圖形上的點。半徑和直徑標註取圓心; 座標標註不含基準點。不認識的類型返回空。</summary>
        public static V2[] MeasuredPoints(Dimension d)
        {
            V2 P(Point3d p) => GeometryReader.To2(p);
            switch (d)
            {
                case RotatedDimension r: return new[] { P(r.XLine1Point), P(r.XLine2Point) };
                case AlignedDimension a: return new[] { P(a.XLine1Point), P(a.XLine2Point) };
                case LineAngularDimension2 l: return new[] { P(l.XLine1Start), P(l.XLine1End), P(l.XLine2Start), P(l.XLine2End) };
                case Point3AngularDimension p: return new[] { P(p.XLine1Point), P(p.XLine2Point) };
                case ArcDimension c: return new[] { P(c.XLine1Point), P(c.XLine2Point) };
                case RadialDimension r: return new[] { P(r.Center) };
                case RadialDimensionLarge r: return new[] { P(r.Center) };
                case DiametricDimension x: return new[] { (P(x.ChordPoint) + P(x.FarChordPoint)) * 0.5 };
                case OrdinateDimension o: return new[] { P(o.DefiningPoint) };
                default: return new V2[0];
            }
        }

        private static void SetStyle(Dimension d, ObjectId style, DimStyleTableRecord rec)
        {
            d.DimensionStyle = style;
            // 標註上原有的大小替代值會蓋過新樣式, 改為新樣式的值; 其他替代值(精度、字首等)不動
            if (d.Dimscale != rec.Dimscale) d.Dimscale = rec.Dimscale;
            if (d.TextStyleId != rec.Dimtxsty) d.TextStyleId = rec.Dimtxsty;  // 收窄用的文字樣式也在此還原
            if (d.Dimtxt != rec.Dimtxt) d.Dimtxt = rec.Dimtxt;
            if (d.Dimasz != rec.Dimasz) d.Dimasz = rec.Dimasz;
            if (d.Dimgap != rec.Dimgap) d.Dimgap = rec.Dimgap;
            if (d.Dimexe != rec.Dimexe) d.Dimexe = rec.Dimexe;
            if (d.Dimexo != rec.Dimexo) d.Dimexo = rec.Dimexo;
        }

        // ---------------- 公共 ----------------
        private DimModel Edit(int index, Action<Dimension> change)
        {
            using (Perf.Redraw.Time()) return EditCore(index, change);
        }
        private DimModel EditCore(int index, Action<Dimension> change)
        {
            _nested = _db.TransactionManager.StartTransaction();
            try
            {
                var d = (Dimension)_nested.GetObject(_scene.Ids[index], OpenMode.ForWrite, false, true);     // 鎖定圖層上的標註平時 Movable 為 false, 不會到這裡
                var inv = new Invariant(d);
                change(d);
                d.RecomputeDimensionBlock(true);
                if (!inv.Holds(d)) throw new InvalidOperationException(Lang.T("測量值或測量點發生變化, 已還原", "测量值或测量点发生变化, 已还原", "The measurement or a definition point changed; reverted"));
                DimModel real = _scene.Reader.Read(_nested, d, index);
                if (real == null) throw new InvalidOperationException(Lang.T("無法讀取更新後的標註圖塊", "无法读取更新后的标注图块", "Cannot read the regenerated dimension block"));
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
                _orig[i] = o = new Original { Text = d.TextPosition, DefaultText = d.UsingDefaultTextPosition, Tmove = d.Dimtmove, Place = GetPlace(d),
                    Chord = d is RadialDimension r ? r.ChordPoint : d is DiametricDimension x ? x.ChordPoint : default,
                    Far = d is DiametricDimension y ? y.FarChordPoint : default };
            return o;
        }
        /// <summary>把半徑/直徑標註的弦點繞圓心轉動; 角度為 0 時恢復原位。</summary>
        private static void Turn(Dimension d, Original org, V2 center, double angle)
        {
            Point3d R(Point3d p)
            {
                if (angle == 0) return p;
                V2 q = GeometryReader.To2(p).RotateAbout(center, angle);
                return new Point3d(q.X, q.Y, p.Z);
            }
            if (d is RadialDimension r) { if (!r.ChordPoint.IsEqualTo(R(org.Chord))) r.ChordPoint = R(org.Chord); }
            else if (d is DiametricDimension x && !x.ChordPoint.IsEqualTo(R(org.Chord))) { x.ChordPoint = R(org.Chord); x.FarChordPoint = R(org.Far); }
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
