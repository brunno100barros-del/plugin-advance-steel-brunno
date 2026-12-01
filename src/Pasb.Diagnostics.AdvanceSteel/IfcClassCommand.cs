using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.DocumentManagement;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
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
/// PASB_CLASSE_IFC_LISTA (ou "Peças alteradas…" na janela): lista as peças do desenho com esse XData, para selecionar e
/// aproximar no desenho ou voltar ao padrão.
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
            if (sel.Status != PromptStatus.OK || sel.Value == null)
            {
                ed.WriteMessage("\nPASB: nenhuma peça selecionada. Para ver as peças com classe IFC alterada, use PASB_CLASSE_IFC_LISTA.\n");
                return;
            }
            var (ids, nonSteel) = Commands.FromCad(sel.Value.GetObjectIds());

            while (true)
            {
                // 1) Classe atual de cada peça: a gravada pelo PASB e a padrão da exportação (leitura descartada: nada é gravado)
                var (parts, notParts) = ReadParts(doc, ids);
                notParts += nonSteel;
                if (parts.Count == 0) { ed.WriteMessage("\nPASB: a seleção não tem peças do Advance Steel (perfis, chapas, peças especiais).\n"); return; }
                if (notParts > 0) ed.WriteMessage($"\nPASB: {notParts} objeto(s) ignorado(s) (não são peças: ligações, parafusos, soldas ou AutoCAD).");
                nonSteel = 0;   // a mensagem sai uma vez só

                // 2) Janela
                IfcClassAction action;
                IfcClassEdit? edit;
                using (var dlg = new IfcClassDialog(parts.Select(p => p.part).ToList(), Version))
                {
                    if (Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg) != DialogResult.OK) { ed.WriteMessage("\nPASB: classe IFC cancelada.\n"); return; }
                    action = dlg.Action; edit = dlg.Result;
                }
                if (action == IfcClassAction.ShowList)
                {
                    // A lista pode voltar peças ao padrão; ao fechar, a janela reabre com os valores relidos.
                    if (ShowList(doc)) return;
                    continue;
                }

                // 3) Gravação: só o XData PASB_CLASSE_IFC, e só nas peças que mudam
                int ok = 0, same = 0, failed = 0;
                string? firstError = null;
                using (doc.LockDocument())
                using (var access = new DocumentAccess(null, false))
                {
                    foreach (var (id, _, part) in parts)
                    {
                        try
                        {
                            IfcOverride? target = action == IfcClassAction.Apply ? edit!.StoredFor(part) : null;
                            if (target == part.Stored) { same++; continue; }
                            if (DatabaseManager.Open(id) is not AtomicElement ae) throw new InvalidOperationException("objeto não é uma peça");
                            if (target is null) ae.removeXData(IfcOverride.XDataName);
                            else ae.setXData(IfcOverride.XDataName, target.ToBytes());
                            ok++;
                        }
                        catch (System.Exception ex) { failed++; firstError ??= ex.Message; }
                    }
                    access.Commit();
                }

                string what = action == IfcClassAction.Apply ? "alterada(s)" : "de volta à classe IFC padrão";
                ed.WriteMessage($"\nPASB: {ok} peça(s) {what}" + (same > 0 ? $"; {same} já estava(m) assim" : "")
                                + (failed > 0 ? $"; {failed} falha(s): {firstError}" : "") + ".");
                ed.WriteMessage("\nPASB: vale na próxima exportação (PASB_EXPORTAR_IFC). Ctrl+Z desfaz. Lista das peças alteradas: PASB_CLASSE_IFC_LISTA.\n");
                return;
            }
        }
        catch (System.Exception ex)
        {
            ed.WriteMessage($"\nPASB: PASB_CLASSE_IFC falhou: {ex.GetType().Name}: {ex.Message}\n");
        }
    }

    [CommandMethod("PASB", "PASB_CLASSE_IFC_LISTA", CommandFlags.Modal | CommandFlags.Redraw)]
    public void ListIfcClass()
    {
        AcDoc? doc = AcApp.DocumentManager.MdiActiveDocument;
        if (doc == null) return;
        try { ShowList(doc); }
        catch (System.Exception ex) { doc.Editor.WriteMessage($"\nPASB: PASB_CLASSE_IFC_LISTA falhou: {ex.GetType().Name}: {ex.Message}\n"); }
    }

    /// <summary>Mostra a lista de peças alteradas. true = o usuário pediu para selecionar peças (já selecionadas e aproximadas).</summary>
    private static bool ShowList(AcDoc doc)
    {
        Editor ed = doc.Editor;
        int resetTotal = 0;
        IReadOnlyList<string> chosen;
        using (var dlg = new IfcClassListDialog(() => ScanChanged(doc), handles => { int n = Reset(doc, handles, out string msg); resetTotal += n; return msg; }, Version))
        {
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg);
            chosen = dlg.Action == IfcClassListAction.Select ? dlg.SelectedHandles : Array.Empty<string>();
        }
        if (resetTotal > 0) ed.WriteMessage($"\nPASB: {resetTotal} peça(s) de volta à classe IFC padrão. Ctrl+Z desfaz.");
        if (chosen.Count == 0) { ed.WriteMessage("\n"); return false; }
        int found = SelectAndZoom(doc, chosen);
        ed.WriteMessage($"\nPASB: {found} peça(s) selecionada(s)" + (found < chosen.Count ? $"; {chosen.Count - found} não encontrada(s)" : "") + ".\n");
        return true;
    }

    /// <summary>Peças da seleção (ligações, soldas e parafusos ficam de fora), com a classe gravada e a padrão.</summary>
    private static (List<(AsId id, string handle, IfcClassPart part)> parts, int notParts) ReadParts(AcDoc doc, AsId[] ids)
    {
        var parts = new List<(AsId, string, IfcClassPart)>();
        int notParts = 0;
        using (doc.LockDocument())
        using (var access = new DocumentAccess(null, false))
        {
            try
            {
                foreach (AsId id in ids)
                {
                    if (DatabaseManager.Open(id) is not AtomicElement ae) { notParts++; continue; }
                    IfcOverride? def = IfcOverride.DefaultFor(CategoryOf(ae));
                    if (def is null) { notParts++; continue; }
                    parts.Add((id, HandleOf(ae), new IfcClassPart(StoredOf(ae), def)));
                }
            }
            finally { access.DiscardAllChanges(); }
        }
        return (parts, notParts);
    }

    /// <summary>Todas as peças do desenho com XData PASB_CLASSE_IFC válido (leitura descartada: nada é gravado).</summary>
    private static IReadOnlyList<IfcClassListRow> ScanChanged(AcDoc doc)
    {
        var rows = new List<IfcClassListRow>();
        using (doc.LockDocument())
        using (var access = new DocumentAccess(null, false))
        {
            try
            {
                DatabaseManager.GetModelObjectIds(out AsId[] ids);
                foreach (AsId id in ids ?? Array.Empty<AsId>())
                {
                    AtomicElement? ae;
                    try { ae = DatabaseManager.Open(id) as AtomicElement; } catch (System.Exception) { continue; }
                    if (ae is null || StoredOf(ae) is not { } ov) continue;
                    rows.Add(new IfcClassListRow(HandleOf(ae), ae.GetType().Name, ProfileOf(ae), ov));
                }
            }
            finally { access.DiscardAllChanges(); }
        }
        return rows;
    }

    /// <summary>Apaga o XData das peças (handles). Uma transação; Ctrl+Z desfaz com o comando.</summary>
    private static int Reset(AcDoc doc, IReadOnlyList<string> handles, out string message)
    {
        int ok = 0, failed = 0;
        string? firstError = null;
        using (doc.LockDocument())
        using (var access = new DocumentAccess(null, false))
        {
            foreach (string h in handles)
            {
                try
                {
                    AsId? id = AsIdOf(doc, h) ?? throw new InvalidOperationException($"peça {h} não encontrada");
                    if (DatabaseManager.Open(id) is not AtomicElement ae) throw new InvalidOperationException($"{h} não é uma peça");
                    ae.removeXData(IfcOverride.XDataName);
                    ok++;
                }
                catch (System.Exception ex) { failed++; firstError ??= ex.Message; }
            }
            access.Commit();
        }
        message = $"{ok} peça(s) de volta ao padrão" + (failed > 0 ? $"; {failed} falha(s): {firstError}" : "") + " (Ctrl+Z desfaz, depois de fechar).";
        return ok;
    }

    /// <summary>Seleciona as peças (grips) e aproxima a vista delas. Devolve quantas achou.</summary>
    private static int SelectAndZoom(AcDoc doc, IReadOnlyList<string> handles)
    {
        var ids = handles.Select(h => CadIdOf(doc, h)).Where(i => i is { IsNull: false, IsErased: false }).Select(i => i!.Value).ToArray();
        if (ids.Length == 0) return 0;
        Extents3d? ext = null;
        using (doc.LockDocument())
        using (Autodesk.AutoCAD.DatabaseServices.Transaction tr = doc.Database.TransactionManager.StartTransaction())
        {
            foreach (ObjectId id in ids)
            {
                try
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is not Entity ent) continue;
                    Extents3d e = ent.GeometricExtents;
                    if (ext is { } acc) { acc.AddExtents(e); ext = acc; } else ext = e;
                }
                catch (System.Exception) { }   // sem extensão (objeto vazio): só não entra no zoom
            }
            tr.Commit();
        }
        if (ext is { } x) ZoomTo(doc.Editor, x);
        doc.Editor.SetImpliedSelection(ids);
        return ids.Length;
    }

    /// <summary>Aproxima a vista atual da caixa (funciona em vistas 3D: a caixa é levada ao sistema da vista).</summary>
    private static void ZoomTo(Editor ed, Extents3d ext)
    {
        using ViewTableRecord view = ed.GetCurrentView();
        Matrix3d toDcs = (Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                          * Matrix3d.Displacement(view.Target - Point3d.Origin)
                          * Matrix3d.PlaneToWorld(view.ViewDirection)).Inverse();
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        Point3d a = ext.MinPoint, b = ext.MaxPoint;
        foreach (double px in new[] { a.X, b.X })
        foreach (double py in new[] { a.Y, b.Y })
        foreach (double pz in new[] { a.Z, b.Z })
        {
            Point3d p = new Point3d(px, py, pz).TransformBy(toDcs);
            x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y);
        }
        double w = Math.Max(x1 - x0, 1), h = Math.Max(y1 - y0, 1);
        double ratio = view.Height > 0 ? view.Width / view.Height : 1;
        if (w / h > ratio) h = w / ratio; else w = h * ratio;
        view.CenterPoint = new Point2d((x0 + x1) / 2, (y0 + y1) / 2);
        view.Width = w * 1.25; view.Height = h * 1.25;
        ed.SetCurrentView(view);
    }

    private static IfcOverride? StoredOf(AtomicElement ae)
    {
        try { return IfcOverride.FromBytes(ae.getXData(IfcOverride.XDataName)); } catch (System.Exception) { return null; }
    }

    /// <summary>Mesma categoria que a exportação usa (ObjectReader → Categories.Of pela cadeia de herança do tipo).</summary>
    private static string CategoryOf(object o)
    {
        var names = new List<string>();
        for (Type? t = o.GetType(); t is not null && t != typeof(object); t = t.BaseType) names.Add(t.Name);
        return Categories.Of(names);
    }

    private static string HandleOf(FilerObject o)
    {
        try { return o.Handle ?? "?"; } catch (System.Exception) { return "?"; }
    }

    private static string ProfileOf(AtomicElement ae)
    {
        try
        {
            return ae switch
            {
                Beam b => b.ProfSectionName ?? "",
                Plate p => "Chapa " + p.Thickness.ToString("0.##", CultureInfo.CurrentCulture) + " mm",
                _ => "",
            };
        }
        catch (System.Exception) { return ""; }
    }

    private static ObjectId? CadIdOf(AcDoc doc, string handle)
    {
        try
        {
            return doc.Database.TryGetObjectId(new Handle(Convert.ToInt64(handle, 16)), out ObjectId id) ? id : null;
        }
        catch (System.Exception) { return null; }
    }

    private static AsId? AsIdOf(AcDoc doc, string handle)
    {
        if (CadIdOf(doc, handle) is not { IsNull: false } cad) return null;
        var (ids, _) = Commands.FromCad(new[] { cad });
        return ids.Length > 0 ? ids[0] : null;
    }

    private static string Version =>
        typeof(IfcClassCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "";
}
