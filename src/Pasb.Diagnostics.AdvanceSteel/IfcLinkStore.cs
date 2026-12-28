using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Pasb.IfcImport.Model;
using Pasb.Ui;
using AcTransaction = Autodesk.AutoCAD.DatabaseServices.Transaction;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>Situação da referência (Xref) de um vínculo no desenho.</summary>
internal sealed record XrefInfo(ObjectId Definition, bool Loaded, bool AtOrigin, bool Placed);

/// <summary>
/// IFC vinculado (docs/IFC-LINK.md): IFC → DWG auxiliar → Xref em 0,0,0. O desenho guarda só a referência e os dados do
/// vínculo (dicionário PASB_IFC_LINKS). Não usa editor nem interface: roda também no accoreconsole (teste automático).
/// </summary>
internal static class IfcLinkStore
{
    private const string DictName = "PASB_IFC_LINKS";
    internal const string LayerName = "PASB_IFC_VINCULADO";

    // ------------------------------------------------------------------ dados do vínculo no desenho

    internal static List<IfcLink> Load(Database db)
    {
        var r = new List<IfcLink>();
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
        if (nod.Contains(DictName))
        {
            var dict = (DBDictionary)tr.GetObject(nod.GetAt(DictName), OpenMode.ForRead);
            foreach (DBDictionaryEntry e in dict)
            {
                if (tr.GetObject(e.Value, OpenMode.ForRead) is not Xrecord x || x.Data == null) continue;
                try { r.Add(IfcLink.FromJson(string.Concat(x.Data.AsArray().Select(v => v.Value as string)))); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
            }
        }
        tr.Commit();
        return r.OrderBy(l => l.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static void Save(Database db, IfcLink link)
    {
        using AcTransaction tr = db.TransactionManager.StartTransaction();
        var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
        DBDictionary dict;
        if (nod.Contains(DictName)) dict = (DBDictionary)tr.GetObject(nod.GetAt(DictName), OpenMode.ForWrite);
        else
        {
            nod.UpgradeOpen();
            dict = new DBDictionary();
            nod.SetAt(DictName, dict);
            tr.AddNewlyCreatedDBObject(dict, true);
        }
        var data = new ResultBuffer();
        string json = link.ToJson();
        for (int k = 0; k < json.Length; k += 250) data.Add(new TypedValue((int)DxfCode.Text, json.Substring(k, Math.Min(250, json.Length - k))));
        if (dict.Contains(link.Id)) ((Xrecord)tr.GetObject(dict.GetAt(link.Id), OpenMode.ForWrite)).Data = data;
        else
        {
            var x = new Xrecord { Data = data };
            dict.SetAt(link.Id, x);
            tr.AddNewlyCreatedDBObject(x, true);
        }
        tr.Commit();
    }

    private static void DeleteRecord(Database db, IfcLink link)
    {
        using AcTransaction tr = db.TransactionManager.StartTransaction();
        var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
        if (nod.Contains(DictName))
        {
            var dict = (DBDictionary)tr.GetObject(nod.GetAt(DictName), OpenMode.ForWrite);
            if (dict.Contains(link.Id)) { DBObject x = tr.GetObject(dict.GetAt(link.Id), OpenMode.ForWrite); dict.Remove(link.Id); x.Erase(); }
        }
        tr.Commit();
    }

    // ------------------------------------------------------------------ opções

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    internal static JsonElement ToOptions(ImportSettings s) => JsonSerializer.SerializeToElement(s, Json);

    internal static ImportSettings Options(IfcLink l) =>
        (l.Options is JsonElement e ? e.Deserialize<ImportSettings>(Json) : null) ?? new ImportSettings { Geometry = ImportGeometry.Mesh };

    internal static ConvertRequest Request(IfcLink l, string ifc)
    {
        ImportSettings s = Options(l);
        return new ConvertRequest { IfcFile = ifc, IncludeOpenings = s.IncludeOpenings, IncludeSpaces = s.IncludeSpaces, WorldCoordinates = true };
    }

    /// <summary>Todos os níveis do arquivo, inclusive os criados depois do vínculo, com as cores lembradas pelo nome.</summary>
    private static ImportChoice Choice(IfcLink l, MeshPackage p)
    {
        ImportSettings s = Options(l);
        var names = new Dictionary<string, string>();
        var colors = new Dictionary<string, short>();
        for (int k = 0; k < p.Storeys.Count; k++)
        {
            names[p.Storeys[k].Key] = p.Storeys[k].Name;
            colors[p.Storeys[k].Key] = s.StoreyColors.FirstOrDefault(c => string.Equals(c.Key, p.Storeys[k].Name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } c
                ? c.Value : ImportNaming.StoreyColor(k);
        }
        return new ImportChoice { IfcFile = l.IfcPath, StoreyNames = names, StoreyColors = colors, Settings = s };
    }

    // ------------------------------------------------------------------ DWG auxiliar

    internal static string DrawingFolder(Database db) => Path.GetDirectoryName(db.Filename)!;
    internal static string DwgPath(IfcLink l, string folder) => Path.GetFullPath(Path.Combine(folder, l.DwgRelative));

    /// <summary>
    /// Gera o DWG auxiliar num arquivo novo, sem tocar no que está em uso. Nulo se o usuário cancelou.
    /// O progresso deixa a interface do AutoCAD rodar (DoEvents): nesses momentos o desenho de trabalho volta a ser o do
    /// usuário, para o editor nunca enxergar o auxiliar.
    /// </summary>
    internal static IfcDrawer.ImportStats? BuildDwg(Database host, double unit, IfcLink link, MeshPackage pkg, string file, Action<int, string> progress, Func<bool> cancelled)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Database previous = HostApplicationServices.WorkingDatabase;
        using var aux = new Database(true, true);
        try
        {
            HostApplicationServices.WorkingDatabase = aux;
            aux.Insunits = host.Insunits;      // mesma unidade: a Xref entra com escala 1
            aux.Measurement = host.Measurement;
            IfcDrawer.ImportStats? st = IfcDrawer.Draw(aux, SymbolUtilityServices.GetBlockModelSpaceId(aux), unit, pkg, Choice(link, pkg), Report, cancelled, link.Base, link.Shows);
            if (st == null) return null;
            SaveAux(aux, previous, file);
            return st;
        }
        finally { HostApplicationServices.WorkingDatabase = previous; }

        void Report(int pct, string stage)
        {
            HostApplicationServices.WorkingDatabase = previous;
            try { progress(pct, stage); }
            finally { HostApplicationServices.WorkingDatabase = aux; }
        }
    }

    /// <summary>
    /// Grava o DWG auxiliar com o desenho do usuário de volta como desenho de trabalho. Gravar o desenho de trabalho faz o
    /// editor adotar a vista ativa dele; como o auxiliar é descartado em seguida, o editor ficava com uma vista apagada e a
    /// faixa de opções derrubava o programa (ERRO FATAL e0434352h, 0.19.0 a 0.20.1).
    /// </summary>
    private static void SaveAux(Database aux, Database host, string file)
    {
        HostApplicationServices.WorkingDatabase = host;
        aux.SaveAs(file, DwgVersion.Current);
    }

    // ------------------------------------------------------------------ mostrar/ocultar níveis e tipos

    /// <summary>Níveis e tipos do vínculo; em vínculos antigos, lidos do DWG auxiliar.</summary>
    internal static LinkContents Contents(IfcLink link, string folder)
    {
        if (link.Contents != null) return link.Contents;
        using var aux = new Database(false, true);
        aux.ReadDwgFile(DwgPath(link, folder), FileShare.ReadWrite, true, "");
        using var tr = aux.TransactionManager.StartOpenCloseTransaction();
        var pieces = new Dictionary<string, (string, string)>();
        foreach (ObjectId id in (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(aux), OpenMode.ForRead))
            if (tr.GetObject(id, OpenMode.ForRead) is Entity e && IfcDrawer.Tag(e) is { } t) pieces[t.id.Length > 0 ? t.id : id.Handle.ToString()] = (t.storey, t.type);
        return link.Contents = LinkContents.From(pieces.Values, Array.Empty<ScanStorey>());
    }

    /// <summary>
    /// Aplica os níveis e tipos ocultos do vínculo às peças do DWG auxiliar e recarrega a Xref. Não relê o IFC.
    /// Devolve quantas peças desenhadas ficaram visíveis e o total.
    /// </summary>
    internal static (int visible, int total) ApplyVisibility(Database db, IfcLink link)
    {
        string source = DwgPath(link, DrawingFolder(db)), temp = source + ".novo";
        int visible = 0, total = 0;
        Database previous = HostApplicationServices.WorkingDatabase;
        try
        {
            using (var aux = new Database(false, true))
            {
                aux.ReadDwgFile(source, FileShare.ReadWrite, true, "");
                aux.CloseInput(true);
                HostApplicationServices.WorkingDatabase = aux;
                using (AcTransaction tr = aux.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(aux), OpenMode.ForRead))
                    {
                        if (tr.GetObject(id, OpenMode.ForRead) is not Entity e || IfcDrawer.Tag(e) is not { } t) continue;
                        bool show = link.Shows(t.storey, t.type);
                        total++;
                        if (show) visible++;
                        if (e.Visible == show) continue;
                        e.UpgradeOpen();
                        e.Visible = show;
                    }
                    tr.Commit();
                }
                SaveAux(aux, previous, temp);
            }
            Apply(db, link, temp);
            return (visible, total);
        }
        finally { HostApplicationServices.WorkingDatabase = previous; IfcEngine.TryDelete(temp); }
    }

    // ------------------------------------------------------------------ Xref

    internal static XrefInfo? FindXref(Database db, IfcLink l)
    {
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        BlockTableRecord? btr = Definition(tr, db, l);
        if (btr == null) return null;
        bool placed = false, atOrigin = true;
        foreach (ObjectId id in ModelReferences(tr, db, btr))
        {
            placed = true;
            atOrigin &= IsAtOrigin((BlockReference)tr.GetObject(id, OpenMode.ForRead));
        }
        return new XrefInfo(btr.ObjectId, btr.XrefStatus == XrefStatus.Resolved, placed && atOrigin, placed);
    }

    private static BlockTableRecord? Definition(AcTransaction tr, Database db, IfcLink l)
    {
        if (l.XrefHandle.Length == 0) return null;   // vínculo novo: ainda sem Xref (o nome pode ser de outro vínculo)
        if (db.TryGetObjectId(new Handle(Convert.ToInt64(l.XrefHandle, 16)), out ObjectId id) && !id.IsNull && !id.IsErased
            && tr.GetObject(id, OpenMode.ForRead) is BlockTableRecord { IsFromExternalReference: true } byHandle) return byHandle;
        // Desenho inserido ou copiado para outro: os handles mudam, o nome fica.
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        return bt.Has(l.XrefName) && tr.GetObject(bt[l.XrefName], OpenMode.ForRead) is BlockTableRecord { IsFromExternalReference: true } byName ? byName : null;
    }

    private static List<ObjectId> ModelReferences(AcTransaction tr, Database db, BlockTableRecord def)
    {
        ObjectId ms = SymbolUtilityServices.GetBlockModelSpaceId(db);
        return def.GetBlockReferenceIds(true, false).Cast<ObjectId>()
            .Where(id => !id.IsErased && ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).OwnerId == ms).ToList();
    }

    private static bool IsAtOrigin(BlockReference b) => b.BlockTransform.IsEqualTo(Matrix3d.Identity, new Tolerance(1e-9, 1e-6));

    /// <summary>
    /// Troca o DWG auxiliar pelo recém-gerado e recarrega a Xref (ou a cria, no primeiro vínculo). A referência fica sempre em
    /// 0,0,0, escala 1, sem rotação. Grava o vínculo no desenho. Devolve true se precisou recolocar a referência na origem.
    /// </summary>
    internal static bool Apply(Database db, IfcLink link, string newDwg)
    {
        string folder = DrawingFolder(db);
        XrefInfo? xref = FindXref(db, link);
        // O AutoCAD mantém aberto o DWG de uma Xref carregada (XLOADCTL): descarregar antes de trocar o arquivo.
        if (xref != null) db.UnloadXrefs(Ids(xref.Definition));

        try { ReplaceDwg(link, folder, newDwg); }
        catch (Exception)
        {
            if (xref is { Loaded: true }) db.ReloadXrefs(Ids(xref.Definition));   // a versão anterior volta para a tela
            throw;
        }

        string pathName = @".\" + link.DwgRelative;
        ObjectId def;
        if (xref == null)
        {
            link.XrefName = LinkRules.Unique(link.XrefName, n => BlockExists(db, n));
            def = db.OverlayXref(pathName, link.XrefName);
            if (def.IsNull) throw new InvalidOperationException("o AutoCAD não aceitou a referência " + pathName);
        }
        else
        {
            def = xref.Definition;
            using (AcTransaction tr = db.TransactionManager.StartTransaction())
            {
                var btr = (BlockTableRecord)tr.GetObject(def, OpenMode.ForWrite);
                if (!string.Equals(btr.PathName, pathName, StringComparison.OrdinalIgnoreCase)) btr.PathName = pathName;
                tr.Commit();
            }
            db.ReloadXrefs(Ids(def));
        }
        link.XrefHandle = def.Handle.ToString();
        bool moved = PlaceAtOrigin(db, def);
        Save(db, link);
        return moved;
    }

    private static void ReplaceDwg(IfcLink link, string folder, string newDwg)
    {
        string target = DwgPath(link, folder);
        try { File.Move(newDwg, target, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Outro computador está com o arquivo aberto: usar outro nome e apontar a Xref para ele.
            string dir = Path.GetDirectoryName(target)!, stem = Path.GetFileNameWithoutExtension(target);
            string free = LinkRules.Unique(stem, n => File.Exists(Path.Combine(dir, n + ".dwg")));
            target = Path.Combine(dir, free + ".dwg");
            File.Move(newDwg, target);
            link.DwgRelative = Path.GetRelativePath(folder, target);
        }
    }

    /// <summary>Garante uma referência no modelo, em 0,0,0. Devolve true se uma existente estava fora do lugar.</summary>
    internal static bool PlaceAtOrigin(Database db, ObjectId definition)
    {
        bool moved = false;
        using AcTransaction tr = db.TransactionManager.StartTransaction();
        var refs = ModelReferences(tr, db, (BlockTableRecord)tr.GetObject(definition, OpenMode.ForRead));
        foreach (ObjectId id in refs)
        {
            var b = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
            if (IsAtOrigin(b)) continue;
            var layer = (LayerTableRecord)tr.GetObject(b.LayerId, OpenMode.ForRead);
            bool locked = layer.IsLocked;
            if (locked) { layer.UpgradeOpen(); layer.IsLocked = false; }
            b.UpgradeOpen();
            b.BlockTransform = Matrix3d.Identity;
            if (locked) layer.IsLocked = true;
            moved = true;
        }
        if (refs.Count == 0)
        {
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
            var b = new BlockReference(Point3d.Origin, definition);
            b.SetDatabaseDefaults(db);
            b.LayerId = EnsureLayer(tr, db);
            ms.AppendEntity(b);
            tr.AddNewlyCreatedDBObject(b, true);
        }
        tr.Commit();
        return moved;
    }

    internal static void SetLoaded(Database db, IfcLink link, bool loaded)
    {
        if (FindXref(db, link) is not { } x) return;
        if (loaded) db.ReloadXrefs(Ids(x.Definition)); else db.UnloadXrefs(Ids(x.Definition));
    }

    /// <summary>Desvincula: tira a Xref e os dados do vínculo. O IFC e o DWG auxiliar ficam no disco.</summary>
    internal static void Remove(Database db, IfcLink link)
    {
        if (FindXref(db, link) is { } x) db.DetachXref(x.Definition);
        DeleteRecord(db, link);
    }

    private static ObjectIdCollection Ids(ObjectId id) => new(new[] { id });

    internal static bool BlockExists(Database db, string name)
    {
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        return ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Has(name);
    }

    private static ObjectId EnsureLayer(AcTransaction tr, Database db)
    {
        var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        if (lt.Has(LayerName)) return lt[LayerName];
        lt.UpgradeOpen();
        var l = new LayerTableRecord { Name = LayerName };
        ObjectId id = lt.Add(l);
        tr.AddNewlyCreatedDBObject(l, true);
        return id;
    }

    /// <summary>Vínculo novo, com nomes livres para a Xref e para o DWG auxiliar (pasta "&lt;desenho&gt;_IFC" ao lado do desenho).</summary>
    internal static IfcLink Create(Database db, string ifc, ImportSettings settings, LinkOrigin origin, IEnumerable<IfcLink> existing)
    {
        string folder = DrawingFolder(db);
        string sub = Path.GetFileNameWithoutExtension(db.Filename) + "_IFC";
        var usedDwg = new HashSet<string>(existing.Select(l => l.DwgRelative), StringComparer.OrdinalIgnoreCase);
        string stem = ImportNaming.Layer("", Path.GetFileNameWithoutExtension(ifc));
        string file = LinkRules.Unique(stem, n => usedDwg.Contains(Path.Combine(sub, n + ".ifc.dwg")));
        return new IfcLink
        {
            IfcPath = ifc, IfcRelative = LinkRules.Relative(folder, ifc), DwgRelative = Path.Combine(sub, file + ".ifc.dwg"),
            XrefName = "IFC_" + stem, Origin = origin, Options = ToOptions(settings),
        };
    }
}
