using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using DimLayout.Core;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace DimLayout.Cad
{
    /// <summary>临时图形高亮和缩放。图形不进数据库, 不影响保存和撤销。</summary>
    internal static class Highlighter
    {
        private static readonly List<Polyline> Items = new List<Polyline>();

        public static void Show(IEnumerable<Obb> boxes, double textHeight, short color)
        {
            foreach (Obb b in boxes)
            {
                double w = 0.12 * textHeight;
                V2[] c = b.Inflate(w * 2).Corners();
                var pl = new Polyline { Closed = true, Color = Color.FromColorIndex(ColorMethod.ByAci, color) };
                for (int i = 0; i < 4; i++) pl.AddVertexAt(i, new Point2d(c[i].X, c[i].Y), 0, w, w);
                TransientManager.CurrentTransientManager.AddTransient(pl, TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());   // 空集合表示所有视口
                Items.Add(pl);
            }
        }

        public static void ShowConflicts(CadScene s, IEnumerable<Conflict> list, short color = 1)
        {
            foreach (Conflict c in list) Show(s.Engine.Regions(c), s.Scene.Dims[c.A].TextHeight, color);
        }

        public static void Clear()
        {
            foreach (Polyline pl in Items)
            {
                try
                {
                    TransientManager.CurrentTransientManager.EraseTransient(pl, new IntegerCollection());
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { /* 视图已关闭 */ }
                pl.Dispose();
            }
            Items.Clear();
        }

        /// <summary>缩放到指定范围(WCS)。考虑了视图方向和扭转角。</summary>
        public static void ZoomTo(Editor ed, Box b, double margin)
        {
            b = b.Inflate(margin);
            using (ViewTableRecord v = ed.GetCurrentView())
            {
                Matrix3d toView = (Matrix3d.Rotation(-v.ViewTwist, v.ViewDirection, v.Target)
                    * Matrix3d.Displacement(v.Target - Point3d.Origin) * Matrix3d.PlaneToWorld(v.ViewDirection)).Inverse();
                var ext = new Extents3d();
                foreach (Point3d p in new[] { new Point3d(b.MinX, b.MinY, 0), new Point3d(b.MaxX, b.MinY, 0),
                                              new Point3d(b.MaxX, b.MaxY, 0), new Point3d(b.MinX, b.MaxY, 0) })
                    ext.AddPoint(p.TransformBy(toView));
                double w = Math.Max(1e-6, ext.MaxPoint.X - ext.MinPoint.X), h = Math.Max(1e-6, ext.MaxPoint.Y - ext.MinPoint.Y);
                double ratio = v.Height > 1e-9 ? v.Width / v.Height : 1.5;
                if (w / h > ratio) h = w / ratio; else w = h * ratio;
                v.CenterPoint = new Point2d((ext.MinPoint.X + ext.MaxPoint.X) / 2, (ext.MinPoint.Y + ext.MaxPoint.Y) / 2);
                v.Width = w; v.Height = h;
                ed.SetCurrentView(v);
            }
        }
    }
}
