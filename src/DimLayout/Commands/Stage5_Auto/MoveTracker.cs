using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using DimLayout.Cad;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace DimLayout.Cad
{
    public sealed partial class PluginApp
    {
        static partial void StartTracking() => Commands.MoveTracker.Start();
    }
}

namespace DimLayout.Commands
{
    /// <summary>
    /// 記住圖形被修改之前的位置, 供「自動重排」按鈕使用。
    /// 事件中只讀取和記錄, 絕不修改圖面, 也不送出任何命令; 記錄只在記憶體中, 關閉圖面後消失。
    /// </summary>
    internal static class MoveTracker
    {
        private const int MaxObjects = 20000, MaxStates = 30;

        private sealed class Track { public Database Db; public readonly Dictionary<ObjectId, List<Pose>> Before = new Dictionary<ObjectId, List<Pose>>(); }
        private static readonly Dictionary<Document, Track> Tracks = new Dictionary<Document, Track>();
        private static bool _started;

        internal static void Start()
        {
            if (_started) return;
            _started = true;
            AcApp.DocumentManager.DocumentCreated += (o, e) => Attach(e.Document);
            AcApp.DocumentManager.DocumentToBeDestroyed += (o, e) => Detach(e.Document);
            foreach (Document d in AcApp.DocumentManager) Attach(d);
        }
        private static void Attach(Document d)
        {
            if (d == null || Tracks.ContainsKey(d)) return;
            Tracks[d] = new Track { Db = d.Database };
            d.Database.ObjectOpenedForModify += OnBeforeModify;
        }
        private static void Detach(Document d)
        {
            if (d == null || !Tracks.TryGetValue(d, out Track t)) return;
            Tracks.Remove(d);
            t.Db.ObjectOpenedForModify -= OnBeforeModify;
        }

        /// <summary>物件即將被修改, 此時仍是原來的狀態。不得拋出例外。</summary>
        private static void OnBeforeModify(object sender, ObjectEventArgs e)
        {
            try
            {
                if (!(e.DBObject is Entity o) || !IsGeometry(o) || o.IsNewObject || !(sender is Database db)) return;
                if (o.OwnerId != db.CurrentSpaceId) return;     // 圖塊定義內部的圖元不需要
                Track t = Tracks.Values.FirstOrDefault(x => x.Db == db);
                if (t == null) return;
                if (!t.Before.TryGetValue(o.ObjectId, out List<Pose> list))
                {
                    if (t.Before.Count >= MaxObjects) return;
                    t.Before[o.ObjectId] = list = new List<Pose>();
                }
                Pose p = PoseOf(o);
                if (p == null || list.Any(x => x.To(p) is V2 v && v.Length == 0)) return;     // 改顏色、圖層等: 位置沒有變
                if (list.Count >= MaxStates) list.RemoveAt(1);      // 保留最初的位置和最近的位置
                list.Add(p);
            }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }

        /// <summary>標註所量的圖形; 文字、引線、標註本身不算。</summary>
        internal static bool IsGeometry(Entity e) => (e is BlockReference && !(e is Table)) || e is Solid || (e is Curve && !(e is Leader) && !(e is Xline) && !(e is Ray));

        private static Pose PoseOf(Entity e)
        {
            var p = new List<V2>(); object kind = e.GetType();
            if (e is BlockReference b)
            {
                kind = b.DynamicBlockTableRecord;
                var m = b.BlockTransform; var c = m.CoordinateSystem3d;
                V2 o = GeometryReader.To2(c.Origin);
                p.Add(o); p.Add(o + new V2(c.Xaxis.X, c.Xaxis.Y)); p.Add(o + new V2(c.Yaxis.X, c.Yaxis.Y));
                return new Pose(kind, p.ToArray());
            }
            if (e is Polyline pl) for (int i = 0; i < Math.Min(pl.NumberOfVertices, 500); i++) p.Add(GeometryReader.To2(pl.GetPoint3dAt(i)));
            else if (e is Line l) { p.Add(GeometryReader.To2(l.StartPoint)); p.Add(GeometryReader.To2(l.EndPoint)); return new Pose(kind, p.ToArray()); }
            Extents3d x = e.GeometricExtents;
            p.Add(GeometryReader.To2(x.MinPoint)); p.Add(GeometryReader.To2(x.MaxPoint));
            return new Pose(kind, p.ToArray());
        }

        /// <summary>
        /// 開啟圖面後移動過、仍在目前空間的圖形, 以及從各個舊位置到現在的位移。復原後回到原位的不包含在內。
        /// </summary>
        /// <param name="reshaped">旋轉、縮放或拉伸過的圖形數。</param>
        internal static Dictionary<ObjectId, List<V2>> Moved(Session s, out int reshaped)
        {
            var res = new Dictionary<ObjectId, List<V2>>();
            reshaped = 0;
            if (!Tracks.TryGetValue(s.Doc, out Track t)) return res;
            foreach (KeyValuePair<ObjectId, List<Pose>> k in t.Before)
            {
                s.Tick();
                if (!k.Key.IsValid || k.Key.IsErased || k.Value.Count == 0) continue;
                try
                {
                    var e = (Entity)s.Tr.GetObject(k.Key, OpenMode.ForRead);
                    if (e.OwnerId != s.Db.CurrentSpaceId) continue;
                    Pose now = PoseOf(e);
                    List<V2?> all = k.Value.Select(p => p.To(now)).ToList();
                    List<V2> off = all.Where(v => v != null && v.Value.Length > 0).Select(v => v.Value).ToList();
                    if (off.Count > 0) res[k.Key] = off;
                    else if (all.Any(v => v == null)) reshaped++;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            return res;
        }
    }
}
