using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Pasb.IfcImport.Model;
using Pasb.Ui;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using AcColorMethod = Autodesk.AutoCAD.Colors.ColorMethod;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;
using AcTransaction = Autodesk.AutoCAD.DatabaseServices.Transaction;

[assembly: CommandClass(typeof(Pasb.Diagnostics.AdvanceSteel.ImportCommand))]

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// PASB_IMPORTAR_IFC (docs/IFC-IMPORT.md): janela de importação → Pasb.IfcImport.exe (xBIM, fora do AutoCAD) gera as malhas →
/// este comando desenha sólidos (Solid3d) ou malhas (SubDMesh), com blocos para peças repetidas, layers e cores por nível.
/// Grava no desenho somente os objetos importados, layers e blocos (Ctrl+Z desfaz a importação inteira).
/// </summary>
public sealed class ImportCommand
{
    [CommandMethod("PASB", "PASB_IMPORTAR_IFC", CommandFlags.Modal)]
    public void Import()
    {
        AcDoc? doc = AcApp.DocumentManager.MdiActiveDocument;
        if (doc == null) return;
        Editor ed = doc.Editor;
        try
        {
            string exe = IfcEngine.ExePath();
            if (!File.Exists(exe)) { ed.WriteMessage($"\nPASB: leitor de IFC não encontrado ({exe}). Reinstale o plugin.\n"); return; }

            // 1) Janela
            Aci.Resolver = i => AcColor.FromColorIndex(AcColorMethod.ByAci, i).ColorValue;
            ImportSettings settings = ImportSettings.Load();
            ImportChoice choice;
            using (var dlg = new ImportDialog(settings, (f, prog, ct) => Scan(exe, f, prog, ct), PickAci, Version))
            {
                if (Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(dlg) != DialogResult.OK || dlg.Choice == null)
                { ed.WriteMessage("\nPASB: importação cancelada.\n"); return; }
                choice = dlg.Choice;
            }
            settings.Save();

            // 2) Leitura e triangulação fora do AutoCAD (0–70%), depois desenho (70–100%), com janela de progresso e Cancelar.
            var clock = Stopwatch.StartNew();
            using var progress = new ImportProgressForm(Path.GetFileName(choice.IfcFile), Version);
            progress.Show();
            System.Windows.Forms.Application.DoEvents();
            var request = new ConvertRequest
            {
                IfcFile = choice.IfcFile, Types = choice.Types, Storeys = choice.StoreyKeys,
                IncludeOpenings = choice.Settings.IncludeOpenings, IncludeSpaces = choice.Settings.IncludeSpaces,
            };
            MeshPackage? pkg = IfcEngine.Convert(exe, request, progress.Report, () => progress.CancelRequested);
            if (pkg == null || progress.CancelRequested) { progress.Close(); ed.WriteMessage("\nPASB: importação cancelada; nada foi desenhado.\n"); return; }
            ed.WriteMessage($"\nPASB: {pkg.Instances.Count} elemento(s), {pkg.Geometries.Count} geometria(s) lidas em {clock.Elapsed.TotalSeconds:0.0} s. Desenhando...");

            // 3) Desenho (cancelar descarta a transação: nada entra no desenho)
            IfcDrawer.ImportStats? st;
            double unit = 1.0 / ExportCommand.UnitToMeters(doc.Database.Insunits.ToString(), out _);   // metros → unidades do desenho
            using (doc.LockDocument())
                st = IfcDrawer.Draw(doc.Database, doc.Database.CurrentSpaceId, unit, pkg, choice,
                    (pct, stage) => { progress.Report(pct, stage); System.Windows.Forms.Application.DoEvents(); }, () => progress.CancelRequested);
            progress.Close();
            if (st == null) { ed.WriteMessage("\nPASB: importação cancelada; nada foi desenhado.\n"); return; }
            ed.WriteMessage($"\nPASB: importação concluída em {clock.Elapsed.TotalSeconds:0.0} s: {st.Summary()}");
            // Enquadra o que foi importado (num desenho novo, a vista inicial não mostra uma estrutura de dezenas de metros).
            if (st.Solids + st.Meshes + st.BlockRefs > 0) doc.SendStringToExecute("._ZOOM _E ", true, false, false);
            foreach (string w in pkg.Warnings.Take(10)) ed.WriteMessage("\nPASB: aviso: " + w);
            if (pkg.Warnings.Count > 10) ed.WriteMessage($"\nPASB: ... e mais {pkg.Warnings.Count - 10} aviso(s).");
            ed.WriteMessage("\nPASB: Ctrl+Z desfaz a importação inteira.\n");
        }
        catch (System.Exception ex)
        {
            ed.WriteMessage($"\nPASB: PASB_IMPORTAR_IFC falhou: {ex.GetType().Name}: {ex.Message}\n");
        }
    }

    // ------------------------------------------------------------------ leitor externo

    /// <summary>Resumo do arquivo. Roda numa thread de fundo (chamado pela janela): sem DoEvents aqui.</summary>
    private static IfcScan Scan(string exe, string ifc, Action<int, string> progress, CancellationToken ct)
    {
        string outp = IfcEngine.TempFile(".json");
        try
        {
            IfcEngine.RunEngine(exe, progress, () => ct.IsCancellationRequested, pumpUi: false, "scan", ifc, outp);
            ct.ThrowIfCancellationRequested();
            return ScanJson.Deserialize(File.ReadAllText(outp));
        }
        finally { IfcEngine.TryDelete(outp); }
    }

    private static short? PickAci(short current)
    {
        var cd = new Autodesk.AutoCAD.Windows.ColorDialog
        {
            Color = AcColor.FromColorIndex(AcColorMethod.ByAci, current),
            IncludeByBlockByLayer = false,
        };
        if (cd.ShowModal() != true) return null;
        return cd.Color.IsByAci ? cd.Color.ColorIndex : current;
    }

    private static string Version =>
        typeof(ImportCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "";
}
