using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Pasb.IfcImport.Model;
using Pasb.Ui;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(Pasb.Diagnostics.AdvanceSteel.LinkTest))]

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>Roda no accoreconsole sobre host.dwg. Pasta e leitor vêm de PASB_TEST_DIR e PASB_TEST_EXE; resultado em resultado.txt.</summary>
public sealed class LinkTest
{
    private readonly List<string> _log = new();
    private int _failed;

    private void Run(string name, Action t)
    {
        try { t(); _log.Add("ok    " + name); }
        catch (System.Exception ex) { _failed++; _log.Add("FALHA " + name + ": " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace); }
    }
    private static void True(bool c, string what) { if (!c) throw new System.Exception(what); }

    /// <summary>Medição com um IFC real (PASB_TEST_BIG): tempos, tamanho do DWG auxiliar e posição.</summary>
    [CommandMethod("PASB_TESTE_GRANDE")]
    public void Big()
    {
        string dir = Environment.GetEnvironmentVariable("PASB_TEST_DIR")!, exe = Environment.GetEnvironmentVariable("PASB_TEST_EXE")!, ifc = Environment.GetEnvironmentVariable("PASB_TEST_BIG")!;
        Database db = AcApp.DocumentManager.MdiActiveDocument.Database;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Log(string t) { _log.Add($"{clock.Elapsed.TotalSeconds,7:0.0} s  {t}"); File.WriteAllLines(Path.Combine(dir, "resultado.txt"), _log); }
        try
        {
            IfcLink l = IfcLinkStore.Create(db, ifc, new ImportSettings { Geometry = ImportGeometry.Mesh }, LinkOrigin.IfcOrigin, new List<IfcLink>());
            l.Stamp = FileStamp.Read(ifc); Log("hash");
            MeshPackage p = IfcEngine.Convert(exe, IfcLinkStore.Request(l, ifc), (_, _) => { }, () => false)!;
            Log($"convertido: {p.Instances.Count} peças, {p.Geometries.Count} geometrias, {p.Geometries.Sum(g => (long)g.TriangleCount)} triângulos, {p.Storeys.Count} níveis, {p.Warnings.Count} avisos");
            Log($"distância da origem: {LinkRules.DistanceFromOrigin(p, null):0.0} m; local: {(p.SiteTransform == null ? "-" : string.Join("; ", p.SiteTransform.Skip(12).Take(3).Select(v => v.ToString("0.###"))))}");
            string tmp = IfcLinkStore.DwgPath(l, dir) + ".novo";
            IfcDrawer.ImportStats st = IfcLinkStore.BuildDwg(db, 1000, l, p, tmp, (_, _) => { }, () => false)!;
            Log($"DWG auxiliar: {new FileInfo(tmp).Length / 1e6:0} MB; {st.Summary()}");
            l.Anchors = LinkRules.TakeAnchors(p, l.Base);
            IfcLinkStore.Apply(db, l, tmp); Log("Xref criada");
            string again = tmp + "2"; File.Copy(IfcLinkStore.DwgPath(l, dir), again); IfcLinkStore.Apply(db, l, again); Log("Xref recarregada");
            l.Contents = LinkContents.From(p);
            Log($"níveis: {string.Join(", ", l.Contents.Storeys.Select(s => $"{s.Name}={s.Count}"))}; tipos: {string.Join(", ", l.Contents.Types.Select(t => $"{t.Name}={t.Count}"))}");
            l.HiddenTypes.Add(l.Contents.Types.OrderByDescending(t => t.Count).First().Name); l.HiddenStoreys.Add(l.Contents.Storeys.OrderByDescending(s => s.Count).First().Name);
            Log("ocultar um tipo e um nível: " + IfcLinkStore.ApplyVisibility(db, l));
            db.SaveAs(Path.Combine(dir, "salvo.dwg"), DwgVersion.Current); Log($"desenho com o vínculo: {new FileInfo(Path.Combine(dir, "salvo.dwg")).Length / 1e3:0} KB");
        }
        catch (System.Exception ex) { Log("FALHA " + ex); }
        Log("0 passaram, 0 falharam");
    }

    [CommandMethod("PASB_TESTE_VINCULO")]
    public void Test()
    {
        string dir = Environment.GetEnvironmentVariable("PASB_TEST_DIR")!, exe = Environment.GetEnvironmentVariable("PASB_TEST_EXE")!;
        Database db = AcApp.DocumentManager.MdiActiveDocument.Database;
        string ifc = Path.Combine(dir, "arq", "niveis.ifc"), ifc2 = Path.Combine(dir, "inst", "niveis.ifc");
        var settings = new ImportSettings { Geometry = ImportGeometry.Mesh };

        int ticks = 0, foreign = 0;
        bool Update(IfcLink l)
        {
            string file = LinkRules.ResolveIfc(l, dir);
            MeshPackage p = IfcEngine.Convert(exe, IfcLinkStore.Request(l, file), (_, _) => { }, () => false)!;
            string tmp = IfcLinkStore.DwgPath(l, dir) + ".novo";
            IfcDrawer.ImportStats st = IfcLinkStore.BuildDwg(db, 1000, l, p, tmp, (_, _) => { ticks++; foreign += HostApplicationServices.WorkingDatabase == db ? 0 : 1; }, () => false)!;
            True(st.Failed == 0 && st.Skipped == 0, "desenho: " + st.Summary());
            l.Stamp = FileStamp.Read(file); l.Anchors = LinkRules.TakeAnchors(p, l.Base);
            return IfcLinkStore.Apply(db, l, tmp);
        }
        Extents3d Box(IfcLink l)
        {
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            ObjectId def = IfcLinkStore.FindXref(db, l)!.Definition;
            var refs = ms.Cast<ObjectId>().Select(i => tr.GetObject(i, OpenMode.ForRead)).OfType<BlockReference>().Where(b => b.BlockTableRecord == def).ToList();
            True(refs.Count == 1, "uma referência, há " + refs.Count);
            return refs[0].GeometricExtents;
        }
        bool Is(Extents3d e, double x0, double y0, double z0, double x1, double y1, double z1) =>
            e.MinPoint.IsEqualTo(new Point3d(x0, y0, z0), new Tolerance(0.01, 0.01)) && e.MaxPoint.IsEqualTo(new Point3d(x1, y1, z1), new Tolerance(0.01, 0.01));

        IfcLink a = IfcLinkStore.Create(db, ifc, settings, LinkOrigin.IfcOrigin, new List<IfcLink>());
        IfcLink b = a;
        Run("vincular dois IFCs com o mesmo nome", () =>
        {
            Update(a);
            b = IfcLinkStore.Create(db, ifc2, settings, LinkOrigin.IfcOrigin, IfcLinkStore.Load(db));
            Update(b);
            True(a.XrefName == "IFC_niveis" && b.XrefName == "IFC_niveis_2" && a.DwgRelative != b.DwgRelative, a.XrefName + " / " + b.XrefName + " / " + b.DwgRelative);
            True(File.Exists(IfcLinkStore.DwgPath(a, dir)) && File.Exists(IfcLinkStore.DwgPath(b, dir)), "DWGs auxiliares");
        });
        Extents3d first = default;
        Run("posição: 0,0,0 do IFC = 0,0,0 do desenho, em mm", () =>
        {
            first = Box(a);
            True(Is(first, -150, -225, 0, 6150, 5150, 6300), "caixa: " + first);
            True(IfcLinkStore.FindXref(db, a) is { Loaded: true, AtOrigin: true, Placed: true }, "Xref carregada na origem");
        });
        Run("a interface só roda com o desenho do usuário como desenho de trabalho", () =>
            True(ticks > 0 && foreign == 0 && HostApplicationServices.WorkingDatabase == db, $"{ticks} chamadas, {foreign} com o DWG auxiliar"));
        void ViewIsAlive(string when)
        {
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            True(tr.GetObject(AcApp.DocumentManager.MdiActiveDocument.Editor.ActiveViewportId, OpenMode.ForRead).Database == db, when);
        }
        Run("vista ativa continua válida depois de vincular (ERRO FATAL e0434352h da 0.20.0)", () => ViewIsAlive("depois de vincular"));
        Run("dados do vínculo gravados no desenho", () =>
        {
            List<IfcLink> all = IfcLinkStore.Load(db);
            True(all.Count == 2 && all.All(l => l.Stamp!.Hash.Length == 64 && l.Anchors.Count == 18), "2 vínculos");
            True(all.Any(l => l.IfcRelative == @"arq\niveis.ifc"), "caminho relativo");
            True(IfcLinkStore.Options(all[0]).Geometry == ImportGeometry.Mesh, "opções");
        });
        Run("atualizar: geometria nova, mesma posição, com Xref carregada (arquivo travado)", () =>
        {
            File.Copy(Path.Combine(dir, "niveis_v2.ifc"), ifc, true);
            True(LinkRules.Compare(a.Stamp, FileStamp.Read(ifc)) == LinkState.Outdated && LinkRules.Compare(b.Stamp, FileStamp.Read(ifc2)) == LinkState.UpToDate, "só o primeiro mudou");
            string before = a.DwgRelative;
            True(!Update(a), "não estava fora do lugar");
            Extents3d e = Box(a);
            True(Is(e, -150, -225, 0, 6150, 5150, 7300), "cobertura 1 m mais alta: " + e);
            True(a.DwgRelative == before && !File.Exists(IfcLinkStore.DwgPath(a, dir) + ".novo"), "mesmo DWG auxiliar, sem sobras");
            Extents3d eb = Box(b); True(Is(eb, -150, -225, 0, 6150, 5150, 6300), "o outro vínculo não muda: " + eb);
        });
        Run("DWG auxiliar aberto por outro computador: usa outro nome", () =>
        {
            IfcLinkStore.SetLoaded(db, a, false);
            string before = a.DwgRelative;
            using (new FileStream(IfcLinkStore.DwgPath(a, dir), FileMode.Open, FileAccess.Read, FileShare.Read)) Update(a);
            True(a.DwgRelative != before && Is(Box(a), -150, -225, 0, 6150, 5150, 7300), a.DwgRelative + " " + Box(a));
        });
        Run("referência movida volta para 0,0,0 na atualização", () =>
        {
            ObjectId def = IfcLinkStore.FindXref(db, a)!.Definition;
            int moved = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead))
                    if (tr.GetObject(id, OpenMode.ForRead) is BlockReference r && r.BlockTableRecord == def)
                    { moved++; r.UpgradeOpen(); r.TransformBy(Matrix3d.Displacement(new Vector3d(500, 0, 0)) * Matrix3d.Rotation(0.3, Vector3d.ZAxis, Point3d.Origin)); }
                tr.Commit();
            }
            True(moved == 1 && !IfcLinkStore.FindXref(db, a)!.AtOrigin, $"percebe que saiu do lugar ({moved}): {IfcLinkStore.FindXref(db, a)} {Box(a)}");
            True(Update(a) && Is(Box(a), -150, -225, 0, 6150, 5150, 7300), "voltou: " + Box(a));
        });
        Run("ocultar nível e tipo sem reler o IFC, e manter na atualização", () =>
        {
            (int vis, int total) Count()
            {
                using var d = new Database(false, true); d.ReadDwgFile(IfcLinkStore.DwgPath(a, dir), FileShare.ReadWrite, true, "");
                using var tr = d.TransactionManager.StartOpenCloseTransaction();
                var all = ((BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(d), OpenMode.ForRead)).Cast<ObjectId>().Select(i => (Entity)tr.GetObject(i, OpenMode.ForRead)).ToList();
                return (all.Count(e => e.Visible), all.Count);
            }
            a.Contents = null;   // vínculo da 0.19: a lista sai do DWG auxiliar
            LinkContents c = IfcLinkStore.Contents(a, dir);
            True(c.Storeys.Count == 3 && c.Types.Sum(t => t.Count) == 18, $"lista lida do DWG: {c.Storeys.Count} níveis, {c.Types.Sum(t => t.Count)} peças");
            a.HiddenStoreys.Add("Cobertura");
            var r = IfcLinkStore.ApplyVisibility(db, a);
            True(r == (16, 18) && Count() == (16, 18), "sem a cobertura (2 vigas): " + r + " " + Count());
            True(IfcLinkStore.FindXref(db, a) is { Loaded: true, AtOrigin: true }, "Xref recarregada em 0,0,0");
            ViewIsAlive("depois de ocultar");
            True(IfcLinkStore.Load(db).Single(l => l.Id == a.Id).HiddenStoreys.Single() == "Cobertura", "gravado no desenho");
            a.HiddenTypes.Add("IfcMember"); IfcLinkStore.ApplyVisibility(db, a);
            True(Count() == (10, 18), "sem cobertura e montantes: " + Count());
            Update(a);
            True(Count() == (10, 18), "a atualização mantém o que está oculto: " + Count());
            a.HiddenStoreys.Clear(); a.HiddenTypes.Clear(); IfcLinkStore.ApplyVisibility(db, a);
            True(Count() == (18, 18) && Is(Box(a), -150, -225, 0, 6150, 5150, 7300), "tudo de volta: " + Count() + " " + Box(a));
        });
        Run("leitor que cai no modo paralelo: repete sozinho com uma thread", () =>
        {
            string fake = Path.Combine(dir, "leitor.cmd");
            File.WriteAllText(fake, "@findstr /c:\"\\\"SingleThread\\\": true\" %2 >nul || exit -1073741819\r\n@\"" + exe + "\" %*\r\n");
            var req = IfcLinkStore.Request(a, ifc);
            var stages = new List<string>();
            MeshPackage p = IfcEngine.Convert(fake, req, (_, s) => stages.Add(s), () => false)!;
            True(p.Instances.Count == 18 && stages.Any(s => s.Contains("nova tentativa")) && !req.SingleThread, "converteu na segunda");
            File.WriteAllText(fake, "@exit -1073741819\r\n");
            string msg = ""; try { IfcEngine.Convert(fake, req, (_, _) => { }, () => false); } catch (System.Exception ex) { msg = ex.Message; }
            True(msg.Contains("0xC0000005"), "queda nas duas: erro claro: " + msg);
        });
        Run("local em coordenadas UTM trazido para 0,0,0", () =>
        {
            IfcLink u = IfcLinkStore.Create(db, Path.Combine(dir, "utm.ifc"), settings, LinkOrigin.Site, IfcLinkStore.Load(db));
            MeshPackage p = IfcEngine.Convert(exe, IfcLinkStore.Request(u, u.IfcPath), (_, _) => { }, () => false)!;
            u.Base = LinkRules.SiteBase(p, null);
            Update(u);
            True(Is(Box(u), -150, -225, 0, 6150, 5150, 6300), "caixa: " + Box(u));
            IfcLinkStore.Remove(db, u);
            True(IfcLinkStore.FindXref(db, u) == null && IfcLinkStore.Load(db).Count == 2, "desvinculado");
        });
        Run("modo sólido", () =>
        {
            IfcLink s = IfcLinkStore.Create(db, ifc2, new ImportSettings { Geometry = ImportGeometry.Solid }, LinkOrigin.IfcOrigin, IfcLinkStore.Load(db));
            Update(s);
            True(Is(Box(s), -150, -225, 0, 6150, 5150, 6300), "caixa: " + Box(s));
            using var d = new Database(false, true); d.ReadDwgFile(IfcLinkStore.DwgPath(s, dir), FileShare.ReadWrite, true, "");
            using var tr = d.TransactionManager.StartOpenCloseTransaction();
            var kinds = ((BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(d), OpenMode.ForRead)).Cast<ObjectId>().GroupBy(i => i.ObjectClass.DxfName).ToDictionary(g => g.Key, g => g.Count());
            _log.Add("      " + string.Join(", ", kinds.Select(k => k.Key + "=" + k.Value)));
            True(kinds.GetValueOrDefault("3DSOLID") > 0 && !kinds.ContainsKey("MESH"), "sólidos");
            IfcLinkStore.Remove(db, s);
        });
        Run("salvar e reabrir: vínculos e Xrefs continuam", () =>
        {
            string copy = Path.Combine(dir, "salvo.dwg");
            db.SaveAs(copy, DwgVersion.Current);
            using var d = new Database(false, true); d.ReadDwgFile(copy, FileShare.ReadWrite, true, "");
            d.ResolveXrefs(false, false);
            List<IfcLink> l = IfcLinkStore.Load(d);
            True(l.Count == 2 && l.All(x => IfcLinkStore.FindXref(d, x) is { Loaded: true, AtOrigin: true }), "resolvidas pelo caminho relativo");
        });
        _log.Add($"{_log.Count(l => l.StartsWith("ok"))} passaram, {_failed} falharam");
        File.WriteAllLines(Path.Combine(dir, "resultado.txt"), _log);
    }
}
