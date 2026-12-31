using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using DimLayout.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(DimLayout.Commands.SettingsCommand))]

namespace DimLayout.Commands
{
    /// <summary>DLSET 設定。儲存在 %AppData%\DimLayout\settings.xml, 對所有圖面生效。</summary>
    public sealed class SettingsCommand
    {
        [CommandMethod("DLSET", CommandFlags.Modal)]
        public void Edit()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                LayoutSettings old = LayoutSettings.Load();
                Lang.Use(old.Language);
                var layers = new List<string>(); var styles = new List<string>();
                using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (ObjectId id in (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead))
                        layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    foreach (ObjectId id in (DimStyleTable)tr.GetObject(doc.Database.DimStyleTableId, OpenMode.ForRead))
                    {
                        string n = ((DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
                        if (n.IndexOf('|') < 0 && n.IndexOf('$') < 0) styles.Add(n);   // 不列外部參照的樣式和子樣式
                    }
                    tr.Commit();
                }
                layers.Sort(StringComparer.CurrentCultureIgnoreCase);
                styles.Sort(StringComparer.CurrentCultureIgnoreCase);
                using (var f = new SettingsForm(old, layers, styles))
                {
                    if (AcApp.ShowModalDialog(f) != System.Windows.Forms.DialogResult.OK) return;
                    f.Result.Save();
                    Lang.Use(f.Result.Language);
                    Cad.PluginApp.OnSettingsChanged(f.Result);
                    doc.Editor.WriteMessage(Lang.T("\n設定已儲存: ", "\n设置已保存: ", "\nSettings saved: ") + LayoutSettings.DefaultPath);
                }
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage(Lang.T("\nDLSET 出錯, 設定未儲存: ", "\nDLSET 出错, 设置未保存: ", "\nDLSET failed, settings not saved: ") + ex.Message); }
        }
    }
}
