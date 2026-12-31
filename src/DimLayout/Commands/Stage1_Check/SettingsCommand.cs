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
    /// <summary>DLSET 设置。保存在 %AppData%\DimLayout\settings.xml, 对所有图纸生效。</summary>
    public sealed class SettingsCommand
    {
        [CommandMethod("DLSET", CommandFlags.Modal)]
        public void Edit()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                var layers = new List<string>();
                using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (ObjectId id in (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead))
                        layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    tr.Commit();
                }
                layers.Sort(StringComparer.CurrentCultureIgnoreCase);
                using (var f = new SettingsForm(LayoutSettings.Load(), layers))
                {
                    if (AcApp.ShowModalDialog(f) != System.Windows.Forms.DialogResult.OK) return;
                    f.Result.Save();
                    doc.Editor.WriteMessage("\n设置已保存: " + LayoutSettings.DefaultPath);
                }
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage("\nDLSET 出错, 设置未保存: " + ex.Message); }
        }
    }
}
