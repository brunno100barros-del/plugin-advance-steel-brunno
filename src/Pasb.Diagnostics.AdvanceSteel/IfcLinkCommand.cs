using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Pasb.IfcImport.Model;
using LinkState = Pasb.IfcImport.Model.LinkState;
using Pasb.Ui;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcAppUi = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;

[assembly: CommandClass(typeof(Pasb.Diagnostics.AdvanceSteel.IfcLinkCommand))]

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// IFC vinculado (docs/IFC-LINK.md). PASB_VINCULAR_IFC abre a janela de vínculos; PASB_ATUALIZAR_IFC atualiza os que mudaram.
/// Não altera peças do Advance Steel nem objetos do usuário: só as Xrefs dos vínculos.
/// </summary>
public sealed class IfcLinkCommand
{
    private static string SettingsPath => Path.Combine(Path.GetDirectoryName(ImportSettings.DefaultPath)!, "link-settings.json");

    [CommandMethod("PASB", "PASB_VINCULAR_IFC", CommandFlags.Modal)]
    public void Manage() => Guard("PASB_VINCULAR_IFC", (doc, folder) =>
    {
        ImportSettings settings = File.Exists(SettingsPath) ? ImportSettings.Load(SettingsPath) : new ImportSettings { Geometry = ImportGeometry.Mesh };
        string message = "";
        double[]? geo = Georeference(doc);
        // Vínculos novos seguem o que já existe no desenho; no primeiro, a origem do IFC.
        LinkOrigin origin = IfcLinkStore.Load(doc.Database).FirstOrDefault()?.Origin ?? LinkOrigin.IfcOrigin;
        while (true)
        {
            Database db = doc.Database;
            List<IfcLink> links = IfcLinkStore.Load(db);
            using var dlg = new IfcLinkDialog(Rows(db, folder, links), settings, message, Version, geo != null, origin);
            DialogResult res = AcAppUi.ShowModalDialog(dlg);
            settings.Save(SettingsPath);
            if (res != DialogResult.OK) return;
            origin = dlg.Origin;
            var chosen = links.Where(l => dlg.Ids.Contains(l.Id)).ToList();
            ActiveView.Check(doc, "antes de " + dlg.Action);
            switch (dlg.Action)
            {
                case IfcLinkAction.Add:
                    message = Link(doc, folder, dlg.Files, settings, dlg.Origin, links, geo);
                    break;
                case IfcLinkAction.Update:
                    message = Update(doc, folder, chosen);
                    break;
                case IfcLinkAction.ReloadFrom:
                    chosen[0].IfcPath = dlg.Files[0];
                    chosen[0].IfcRelative = LinkRules.Relative(folder, dlg.Files[0]);
                    message = Update(doc, folder, chosen);
                    break;
                case IfcLinkAction.Visibility:
                    message = ChooseVisible(doc, folder, chosen[0]) ?? message;
                    break;
                case IfcLinkAction.Load or IfcLinkAction.Unload:
                    foreach (IfcLink l in chosen) IfcLinkStore.SetLoaded(db, l, dlg.Action == IfcLinkAction.Load);
                    message = $"{chosen.Count} IFC(s) {(dlg.Action == IfcLinkAction.Load ? "carregado(s)" : "descarregado(s): continuam vinculados, mas não aparecem no desenho")}.";
                    break;
                case IfcLinkAction.Remove:
                    foreach (IfcLink l in chosen) IfcLinkStore.Remove(db, l);
                    message = $"{chosen.Count} IFC(s) desvinculado(s).";
                    break;
            }
            message += ViewWarning(doc, dlg.Action.ToString());
        }
    });

    [CommandMethod("PASB", "PASB_ATUALIZAR_IFC", CommandFlags.Modal)]
    public void UpdateOutdated() => Guard("PASB_ATUALIZAR_IFC", (doc, folder) =>
    {
        List<IfcLink> links = IfcLinkStore.Load(doc.Database);
        var need = Rows(doc.Database, folder, links).Where(r => r.NeedsUpdate && r.State != LinkState.Missing).Select(r => r.Id).ToHashSet();
        string msg = need.Count == 0 ? "todos os IFCs vinculados estão em dia." : Update(doc, folder, links.Where(l => need.Contains(l.Id)).ToList());
        doc.Editor.WriteMessage("\nPASB: " + msg + "\n");
        ViewWarning(doc, "atualizar pelo aviso");
    });

    /// <summary>Aviso se a vista ativa se perdeu na operação; vazio se está boa.</summary>
    private static string ViewWarning(AcDoc doc, string stage)
    {
        if (ActiveView.Check(doc, "fim de " + stage)) return "";
        doc.Editor.WriteMessage($"\nPASB: ATENÇÃO: {ActiveView.Warning}.\n");
        return $" ATENÇÃO: {ActiveView.Warning}.";
    }

    private static void Guard(string command, Action<AcDoc, string> body)
    {
        AcDoc? doc = AcApp.DocumentManager.MdiActiveDocument;
        if (doc == null) return;
        try
        {
            // O DWG auxiliar fica ao lado do desenho e a Xref usa caminho relativo: o desenho precisa ter uma pasta.
            if (!doc.IsNamedDrawing)
            {
                MessageBox.Show("Salve o desenho antes de vincular um IFC. O arquivo convertido fica numa pasta ao lado do desenho.", "PASB", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!File.Exists(IfcEngine.ExePath())) { doc.Editor.WriteMessage($"\nPASB: leitor de IFC não encontrado ({IfcEngine.ExePath()}). Reinstale o plugin.\n"); return; }
            IfcLinkMonitor.Busy = true;
            IfcLinkMonitor.CloseToast();
            using (doc.LockDocument()) body(doc, Path.GetDirectoryName(doc.Name)!);
        }
        catch (System.Exception ex) { doc.Editor.WriteMessage($"\nPASB: {command} falhou: {ex.GetType().Name}: {ex.Message}\n"); }
        finally { IfcLinkMonitor.Busy = false; }
    }

    // ------------------------------------------------------------------ situação

    private static List<IfcLinkRow> Rows(Database db, string folder, List<IfcLink> links)
    {
        // Uma unidade de rede fora do ar pode demorar a responder: a janela abre mesmo assim, com "Verificando...".
        var states = links.ToDictionary(l => l.Id, l => Task.Run(() =>
        {
            string file = LinkRules.ResolveIfc(l, folder);
            LinkState s = LinkRules.Compare(l.Stamp, FileStamp.Stat(file));
            return s == LinkState.Checking && FileStamp.Read(file) is { } full ? LinkRules.Compare(l.Stamp, full) : s;
        }));
        Task.WaitAll(states.Values.ToArray<Task>(), 10_000);
        return links.Select(l =>
        {
            XrefInfo? x = IfcLinkStore.FindXref(db, l);
            return new IfcLinkRow(l.Id, l.DisplayName, states[l.Id] is { IsCompletedSuccessfully: true } t ? t.Result : LinkState.Checking,
                x == null || !File.Exists(IfcLinkStore.DwgPath(l, folder)), x is { Loaded: true }, x is { AtOrigin: true }, l.Origin, l.IfcPath, l.UpdatedUtc, l.HasHidden);
        }).ToList();
    }

    // ------------------------------------------------------------------ mostrar/ocultar

    /// <summary>Janela com os níveis e tipos do IFC; devolve o resumo ou nulo se o usuário cancelou.</summary>
    private static string? ChooseVisible(AcDoc doc, string folder, IfcLink l)
    {
        Cursor.Current = Cursors.WaitCursor;
        try
        {
            using (var dlg = new IfcLinkFilterDialog(l.DisplayName, IfcLinkStore.Contents(l, folder), l.HiddenStoreys, l.HiddenTypes, Version))
            {
                if (AcAppUi.ShowModalDialog(dlg) != DialogResult.OK) return null;
                l.HiddenStoreys = dlg.HiddenStoreys; l.HiddenTypes = dlg.HiddenTypes;
            }
            Cursor.Current = Cursors.WaitCursor;
            var (visible, total) = IfcLinkStore.ApplyVisibility(doc.Database, l);
            doc.Editor.Regen();
            return $"{l.DisplayName}: {visible} de {total} objeto(s) aparecendo.";
        }
        catch (System.Exception ex)
        {
            doc.Editor.WriteMessage($"\nPASB: ATENÇÃO: {l.DisplayName}: {ex.Message}\n");
            return $"Não foi possível mudar o que aparece em {l.DisplayName}: {ex.Message}";
        }
        finally { Cursor.Current = Cursors.Default; }
    }

    // ------------------------------------------------------------------ vincular e atualizar

    private static string Link(AcDoc doc, string folder, IReadOnlyList<string> files, ImportSettings settings, LinkOrigin origin, List<IfcLink> existing, double[]? geo)
    {
        var known = existing.Select(l => Path.GetFullPath(LinkRules.ResolveIfc(l, folder))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = files.Where(f => known.Contains(Path.GetFullPath(f))).ToList();
        var all = new List<IfcLink>(existing);
        var fresh = new List<IfcLink>();
        foreach (string f in files.Except(skipped))
        {
            IfcLink l = IfcLinkStore.Create(doc.Database, f, settings, origin, all);
            all.Add(l); fresh.Add(l);
        }
        string msg = fresh.Count == 0 ? "" : Update(doc, folder, fresh, existing.FirstOrDefault(l => l.Origin == LinkOrigin.Site)?.Base, geo);
        if (fresh.Count > 0 && existing.Count == 0) doc.SendStringToExecute("._ZOOM _E ", true, false, false);
        return msg + (skipped.Count > 0 ? $" Já vinculado(s): {string.Join(", ", skipped.Select(Path.GetFileName))}." : "");
    }

    /// <summary>Converte e recarrega cada vínculo; um arquivo com erro não impede os outros. Devolve o resumo.</summary>
    private static string Update(AcDoc doc, string folder, List<IfcLink> links, double[]? sharedBase = null, double[]? geo = null)
    {
        Editor ed = doc.Editor;
        double unit = 1.0 / ExportCommand.UnitToMeters(doc.Database.Insunits.ToString(), out _);
        int ok = 0;
        var problems = new List<string>();
        for (int k = 0; k < links.Count; k++)
        {
            IfcLink l = links[k];
            string label = links.Count == 1 ? l.DisplayName : $"{l.DisplayName}  ({k + 1} de {links.Count})";
            var clock = Stopwatch.StartNew();
            string? temp = null;
            using var progress = new ImportProgressForm(label, Version);
            try
            {
                string file = LinkRules.ResolveIfc(l, folder);
                // A versão é lida antes da conversão: se o IFC mudar no meio, o próximo aviso acusa.
                FileStamp stamp = FileStamp.Read(file) ?? throw new IOException(File.Exists(file) ? "o arquivo está sendo gravado por outro programa" : "arquivo não encontrado: " + file);
                progress.Show();
                System.Windows.Forms.Application.DoEvents();
                MeshPackage? pkg = IfcEngine.Convert(IfcEngine.ExePath(), IfcLinkStore.Request(l, file), progress.Report, () => progress.CancelRequested);
                if (pkg == null) return Summary(ok, problems, "cancelado");
                ActiveView.Check(doc, "conversão do IFC");

                bool first = l.Stamp == null;
                if (first) FixOrigin(l, pkg, geo, ref sharedBase, progress);
                double? shift = first ? null : LinkRules.WholeModelShift(l.Anchors, pkg, l.Base);

                temp = Path.Combine(folder, l.DwgRelative) + ".novo";
                IfcDrawer.ImportStats? st = IfcLinkStore.BuildDwg(doc.Database, unit, l, pkg, temp,
                    (pct, stage) => { progress.Report(pct, stage); System.Windows.Forms.Application.DoEvents(); }, () => progress.CancelRequested);
                ActiveView.Check(doc, "geração do DWG auxiliar");
                if (st == null) return Summary(ok, problems, "cancelado");
                progress.Report(100, "Recarregando a referência no desenho");
                System.Windows.Forms.Application.DoEvents();

                l.Stamp = stamp; l.UpdatedUtc = DateTime.UtcNow; l.Contents = LinkContents.From(pkg); l.Anchors = LinkRules.TakeAnchors(pkg, l.Base);
                l.IfcPath = file; l.IfcRelative = LinkRules.Relative(folder, file);
                bool moved = IfcLinkStore.Apply(doc.Database, l, temp);
                ActiveView.Check(doc, "recarga da Xref");
                ok++;
                ed.WriteMessage($"\nPASB: {l.DisplayName} {(first ? "vinculado" : "atualizado")} em {clock.Elapsed.TotalSeconds:0.0} s: {st.Summary()}");
                foreach (string w in pkg.Warnings.Take(5)) ed.WriteMessage("\nPASB: aviso: " + w);
                if (moved) ed.WriteMessage($"\nPASB: {l.DisplayName} estava fora do lugar e voltou para 0,0,0.");
                if (st.Failed > 0) problems.Add($"{l.DisplayName}: {st.Failed} peça(s) com erro");
                if (shift is double d) problems.Add($"{l.DisplayName}: o modelo inteiro andou {d:0.###} m desde a versão anterior; confira a origem usada na exportação do IFC");
            }
            catch (System.Exception ex) { problems.Add($"{l.DisplayName}: {ex.Message}"); }
            finally { progress.Close(); if (temp != null) IfcEngine.TryDelete(temp); }
        }
        ed.Regen();
        return Summary(ok, problems, null);

        string Summary(int n, List<string> bad, string? end)
        {
            foreach (string p in bad) ed.WriteMessage("\nPASB: ATENÇÃO: " + p + ".");
            ed.WriteMessage("\n");
            return $"{n} de {links.Count} IFC(s) pronto(s)" + (end != null ? " (" + end + ")" : "") + (bad.Count > 0 ? ". Atenção: " + string.Join("; ", bad) : "") + ".";
        }
    }

    /// <summary>
    /// Define, uma única vez, a matriz do vínculo. IFC em coordenadas de obra ficaria a centenas de km: oferece a
    /// georreferência do desenho ou, sem ela, o local do IFC como 0,0,0.
    /// </summary>
    private static void FixOrigin(IfcLink l, MeshPackage pkg, double[]? geo, ref double[]? shared, Form owner)
    {
        double far = LinkRules.DistanceFromOrigin(pkg, null);
        if (l.Origin == LinkOrigin.IfcOrigin && far > LinkRules.FarMetres)
        {
            bool useGeo = geo != null && LinkRules.DistanceFromOrigin(pkg, geo) < LinkRules.FarMetres;
            bool useSite = !useGeo && LinkRules.SiteBase(pkg, shared) is { } site && LinkRules.DistanceFromOrigin(pkg, site) < LinkRules.FarMetres;
            string how = useGeo ? "Usar a georreferência da exportação IFC deste desenho?\n\nSim: o IFC cai no lugar dele em relação ao seu modelo."
                                : "Colocar o local do IFC (IfcSite) no 0,0,0 do desenho?\n\nSim: o modelo fica perto da origem, sempre no mesmo lugar.";
            if ((useGeo || useSite) && MessageBox.Show(owner, $"{l.DisplayName} está a {far / 1000:0} km da origem 0,0,0 (coordenadas de obra).\n\n{how}\nNão: mantém as coordenadas do IFC, longe da origem.",
                    "PASB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                l.Origin = useGeo ? LinkOrigin.Georeference : LinkOrigin.Site;
        }
        if (l.Origin == LinkOrigin.Georeference) l.Base = geo ?? throw new InvalidOperationException("este desenho não tem georreferência de exportação");
        if (l.Origin != LinkOrigin.Site) return;
        l.Base = LinkRules.SiteBase(pkg, shared);
        shared ??= l.Base;
    }

    private static double[]? Georeference(AcDoc doc) =>
        LinkGeoreference.FromExport(ExportSettings.Load(), doc.Name, ExportCommand.UnitToMeters(doc.Database.Insunits.ToString(), out _));

    private static string Version =>
        typeof(IfcLinkCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "";
}
