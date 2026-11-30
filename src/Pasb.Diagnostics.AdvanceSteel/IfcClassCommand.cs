using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.DocumentManagement;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Pasb.Model;
using Pasb.Ui;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;
using AsId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;

[assembly: CommandClass(typeof(Pasb.Diagnostics.AdvanceSteel.IfcClassCommand))]

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// PASB_CLASSE_IFC (docs/CLASSE-IFC.md): define a classe IFC4 das peças selecionadas (ex.: perfis de uma laje → IfcSlab FLOOR).
/// A escolha fica na peça, no XData do Advance Steel "PASB_CLASSE_IFC", e vale para toda exportação do PASB_EXPORTAR_IFC
/// (e do conector IA). Só grava esse registro: nenhuma outra propriedade da peça muda. Ctrl+Z desfaz.
/// </summary>
public sealed class IfcClassCommand
{
    [CommandMethod("PASB", "PASB_CLASSE_IFC", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public void SetIfcClass()
    {
        AcDoc? doc = AcApp.DocumentManager.MdiActiveDocument;
        if (doc == null) return;
        Editor ed = doc.Editor;
        try
        {
            PromptSelectionResult sel = ed.SelectImplied();
            if (sel.Status != PromptStatus.OK || sel.Value == null)
                sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nPASB: selecione as peças (perfis, chapas) para definir a classe IFC: " });
            if (sel.Status != PromptStatus.OK || sel.Value == null) { ed.WriteMessage("\nPASB: nenhuma peça selecionada.\n"); return; }
            var (ids, nonSteel) = Commands.FromCad(sel.Value.GetObjectIds());

            // 1) Classe atual de cada peça (transação descartada: nada é gravado na leitura)
            var parts = new List<(AsId id, IfcOverride? current)>();
            int notParts = nonSteel;
            using (doc.LockDocument())
            using (var access = new DocumentAccess(null, false))
            {
                try
                {
                    foreach (AsId id in ids)
                    {
                        // Peças físicas (perfis, chapas, peças especiais); ligações, soldas e parafusos ficam de fora.
                        if (DatabaseManager.Open(id) is not AtomicElement ae) { notParts++; continue; }
                        IfcOverride? cur = null;
                        try { cur = IfcOverride.FromBytes(ae.getXData(IfcOverride.XDataName)); } catch (System.Exception) { }
                        parts.Add((id, cur));
                    }
                }
                finally { access.DiscardAllChanges(); }
            }
            if (parts.Count == 0) { ed.WriteMessage("\nPASB: a seleção não tem peças do Advance Steel (perfis, chapas, peças especiais).\n"); return; }
            if (notParts > 0) ed.WriteMessage($"\nPASB: {notParts} objeto(s) ignorado(s) (não são peças: ligações, parafusos, soldas ou AutoCAD).");

            var withOv = parts.Where(p => p.current is not null).Select(p => p.current!).ToList();
            IfcOverride? common = withOv.Count == parts.Count && withOv.Distinct().Count() == 1 ? withOv[0] : null;

            // 2) Janela
            IfcClassAction action;
            IfcOverride? chosen;
            using (var dlg = new IfcClassDialog(parts.Count, common, withOv.Count, Version))
            {
                if (Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg) != DialogResult.OK) { ed.WriteMessage("\nPASB: classe IFC cancelada.\n"); return; }
                action = dlg.Action; chosen = dlg.Result;
            }

            // 3) Gravação: só o XData PASB_CLASSE_IFC
            int ok = 0, failed = 0;
            string? firstError = null;
            using (doc.LockDocument())
            using (var access = new DocumentAccess(null, false))
            {
                foreach (var (id, current) in parts)
                {
                    try
                    {
                        if (DatabaseManager.Open(id) is not AtomicElement ae) throw new InvalidOperationException("objeto não é uma peça");
                        if (action == IfcClassAction.Apply) ae.setXData(IfcOverride.XDataName, chosen!.ToBytes());
                        else if (current is not null) ae.removeXData(IfcOverride.XDataName);
                        else continue;   // já estava no padrão
                        ok++;
                    }
                    catch (System.Exception ex) { failed++; firstError ??= ex.Message; }
                }
                access.Commit();
            }

            string what = action == IfcClassAction.Apply ? "com classe IFC " + chosen : "de volta à classe IFC padrão";
            ed.WriteMessage($"\nPASB: {ok} peça(s) {what}" + (failed > 0 ? $"; {failed} falha(s): {firstError}" : "") + ".");
            ed.WriteMessage("\nPASB: vale na próxima exportação (PASB_EXPORTAR_IFC). Ctrl+Z desfaz.\n");
        }
        catch (System.Exception ex)
        {
            ed.WriteMessage($"\nPASB: PASB_CLASSE_IFC falhou: {ex.GetType().Name}: {ex.Message}\n");
        }
    }

    private static string Version =>
        typeof(IfcClassCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "";
}
