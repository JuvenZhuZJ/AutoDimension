using System;
using System.Collections.Generic;

namespace DimLayout.Core
{
    /// <summary>二維點/向量(圖形單位, WCS XY 平面)。</summary>
    public readonly struct V2
    {
        public readonly double X, Y;
        public V2(double x, double y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) => new V2(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new V2(a.X - b.X, a.Y - b.Y);
        public static V2 operator -(V2 a) => new V2(-a.X, -a.Y);
        public static V2 operator *(V2 a, double k) => new V2(a.X * k, a.Y * k);
        public double Dot(V2 b) => X * b.X + Y * b.Y;
        public double Cross(V2 b) => X * b.Y - Y * b.X;
        public double Length => Math.Sqrt(X * X + Y * Y);
        /// <summary>逆時針旋轉 90 度。</summary>
        public V2 Perp => new V2(-Y, X);
        public V2 Unit
        {
            get { double l = Length; return l < 1e-12 ? new V2(1, 0) : new V2(X / l, Y / l); }
        }
        public V2 Rotate(double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return new V2(X * c - Y * s, X * s + Y * c);
        }
        public V2 RotateAbout(V2 center, double angle) => center + (this - center).Rotate(angle);
        public override string ToString() => $"({X:0.###}, {Y:0.###})";
    }

    /// <summary>軸對齊包圍盒, 僅用於空間索引粗篩。</summary>
    public readonly struct Box
    {
        public readonly double MinX, MinY, MaxX, MaxY;
        public Box(double x0, double y0, double x1, double y1)
        {
            MinX = Math.Min(x0, x1); MinY = Math.Min(y0, y1);
            MaxX = Math.Max(x0, x1); MaxY = Math.Max(y0, y1);
        }
        public bool Intersects(in Box b) =>
            MinX <= b.MaxX && b.MinX <= MaxX && MinY <= b.MaxY && b.MinY <= MaxY;
        public bool Contains(in Box b) => MinX <= b.MinX && MinY <= b.MinY && b.MaxX <= MaxX && b.MaxY <= MaxY;
        public Box Inflate(double d)
        {
            // 負膨脹過大時退化為中心點, 避免 min/max 顛倒
            double dx = Math.Max(d, -(MaxX - MinX) / 2), dy = Math.Max(d, -(MaxY - MinY) / 2);
            return new Box(MinX - dx, MinY - dy, MaxX + dx, MaxY + dy);
        }
        public Box Union(in Box b) => new Box(Math.Min(MinX, b.MinX), Math.Min(MinY, b.MinY),
                                              Math.Max(MaxX, b.MaxX), Math.Max(MaxY, b.MaxY));
        public static Box Of(IEnumerable<V2> pts)
        {
            double a = double.MaxValue, b = double.MaxValue, c = double.MinValue, d = double.MinValue;
            foreach (V2 p in pts)
            {
                a = Math.Min(a, p.X); b = Math.Min(b, p.Y);
                c = Math.Max(c, p.X); d = Math.Max(d, p.Y);
            }
            return new Box(a, b, c, d);
        }
    }

    /// <summary>線段。</summary>
    public readonly struct Seg
    {
        public readonly V2 A, B;
        public Seg(V2 a, V2 b) { A = a; B = b; }
        public Box Box => new Box(A.X, A.Y, B.X, B.Y);
        public double Length => (B - A).Length;
        public V2 Mid => (A + B) * 0.5;
    }

    /// <summary>帶方向的矩形(旋轉後的文字邊框)。</summary>
    public readonly struct Obb
    {
        public readonly V2 C, U;            // 中心, 寬度方向單位向量
        public readonly double HW, HH;      // 半寬, 半高
        public Obb(V2 c, V2 u, double hw, double hh) { C = c; U = u.Unit; HW = hw; HH = hh; }
        public V2 V => U.Perp;
        public V2[] Corners()
        {
            V2 a = U * HW, b = V * HH;
            return new[] { C - a - b, C + a - b, C + a + b, C - a + b };
        }
        public Box Box
        {
            get
            {
                double ex = Math.Abs(U.X) * HW + Math.Abs(U.Y) * HH;
                double ey = Math.Abs(U.Y) * HW + Math.Abs(U.X) * HH;
                return new Box(C.X - ex, C.Y - ey, C.X + ex, C.Y + ey);
            }
        }
        public Obb Inflate(double d) => new Obb(C, U, Math.Max(1e-9, HW + d), Math.Max(1e-9, HH + d));
        public Obb Move(V2 v) => new Obb(C + v, U, HW, HH);
        /// <summary>在方向 d 上的投影半徑。</summary>
        public double Radius(V2 d) => Math.Abs(U.Dot(d)) * HW + Math.Abs(V.Dot(d)) * HH;
    }

    /// <summary>精確相交判斷。</summary>
    public static class Geo
    {
        /// <summary>分離軸定理: 兩個旋轉矩形是否有公共面積。</summary>
        public static bool Overlap(in Obb a, in Obb b)
        {
            V2 d = b.C - a.C;
            return Hit(a.U, d, a, b) && Hit(a.V, d, a, b) && Hit(b.U, d, a, b) && Hit(b.V, d, a, b);
        }
        private static bool Hit(V2 axis, V2 d, in Obb a, in Obb b) =>
            Math.Abs(d.Dot(axis)) < a.Radius(axis) + b.Radius(axis);

        /// <summary>線段是否進入矩形內部(變換到矩形局部座標後做 Liang-Barsky 裁剪)。</summary>
        public static bool Overlap(in Obb r, in Seg s)
        {
            V2 p = s.A - r.C, q = s.B - r.C;
            double t0 = 0, t1 = 1;
            double x0 = p.Dot(r.U), y0 = p.Dot(r.V);
            double dx = q.Dot(r.U) - x0, dy = q.Dot(r.V) - y0;
            return Clip(-dx, x0 + r.HW, ref t0, ref t1) && Clip(dx, r.HW - x0, ref t0, ref t1)
                && Clip(-dy, y0 + r.HH, ref t0, ref t1) && Clip(dy, r.HH - y0, ref t0, ref t1);
        }
        private static bool Clip(double p, double q, ref double t0, ref double t1)
        {
            if (Math.Abs(p) < 1e-12) return q > 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }

        /// <summary>
        /// 兩條標註線是否重疊。
        /// 平行時: 間距小於 near 且重合長度大於 eps; 不平行時: 在雙方內部真正交叉。
        /// 連續標註首尾相接(只共用端點)不算重疊。
        /// </summary>
        public static bool LinesOverlap(in Seg a, in Seg b, double eps, double near)
        {
            double la = a.Length, lb = b.Length;
            if (la <= eps || lb <= eps) return false;
            V2 u = (a.B - a.A) * (1 / la), w = (b.B - b.A) * (1 / lb);
            double cross = u.Cross(w);
            if (Math.Abs(cross) < 2e-3)
            {
                double s0 = (b.A - a.A).Dot(u), s1 = (b.B - a.A).Dot(u);
                double lo = Math.Max(0, Math.Min(s0, s1)), hi = Math.Min(la, Math.Max(s0, s1));
                if (hi - lo <= eps) return false;
                return Math.Abs(u.Cross(b.Mid - a.A)) < near;
            }
            V2 d = b.A - a.A;
            double t = d.Cross(w) / cross, k = d.Cross(u) / cross;
            return t > eps && t < la - eps && k > eps && k < lb - eps;
        }

        /// <summary>點到線段的距離。</summary>
        public static double Distance(Seg s, V2 p)
        {
            V2 v = s.B - s.A; double l = v.Dot(v);
            double t = l < 1e-24 ? 0 : Math.Max(0, Math.Min(1, (p - s.A).Dot(v) / l));
            return (s.A + v * t - p).Length;
        }

        /// <summary>把圓弧離散成折線段。a0 到 a1 為弧度, 逆時針。</summary>
        public static IEnumerable<Seg> FlattenArc(V2 c, double r, double a0, double a1)
        {
            int n = ArcSteps(a1 - a0);
            V2 prev = c + new V2(Math.Cos(a0), Math.Sin(a0)) * r;
            for (int i = 1; i <= n; i++)
            {
                double a = a0 + (a1 - a0) * i / n;
                V2 p = c + new V2(Math.Cos(a), Math.Sin(a)) * r;
                yield return new Seg(prev, p);
                prev = p;
            }
        }
        /// <summary>每 3 度一段, 弦高誤差約為半徑的萬分之三點五。</summary>
        public static int ArcSteps(double sweep) =>
            Math.Max(4, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 60)));
    }
}
