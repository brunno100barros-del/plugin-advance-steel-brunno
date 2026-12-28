using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Pasb.IfcImport.Model;
using Pasb.Ui;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using AcColorMethod = Autodesk.AutoCAD.Colors.ColorMethod;
using AcTransaction = Autodesk.AutoCAD.DatabaseServices.Transaction;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// Desenha um pacote de malhas (IFC já triangulado) num banco de dados: no desenho aberto (Importar IFC) ou num DWG auxiliar
/// (IFC vinculado). Não usa o editor nem a interface, para funcionar também no accoreconsole.
/// </summary>
internal static class IfcDrawer
{
    private const string RegApp = "PASB_IFC";

    // ------------------------------------------------------------------ desenho

    internal sealed class ImportStats
    {
        public int Solids, Meshes, FallbackMeshes, Skipped, BlockDefs, BlockRefs, Orthonormalized, Baked, Failed;
        public string? FirstError;
        public readonly SortedSet<string> Layers = new(StringComparer.OrdinalIgnoreCase);
        public string Summary() =>
            $"{Solids} sólido(s), {Meshes} malha(s)" + (FallbackMeshes > 0 ? $" ({FallbackMeshes} como malha por falha na conversão em sólido)" : "") +
            (BlockDefs > 0 ? $", {BlockRefs} inserção(ões) de {BlockDefs} bloco(s)" : "") +
            (Orthonormalized > 0 ? $", {Orthonormalized} posição(ões) com eixos levemente tortos corrigida(s)" : "") +
            (Baked > 0 ? $", {Baked} peça(s) com escala não uniforme desenhada(s) já transformada(s)" : "") +
            (Skipped > 0 ? $", {Skipped} não importado(s)" : "") +
            (Failed > 0 ? $", {Failed} com erro (primeiro: {FirstError})" : "") + $"; layers: {string.Join(", ", Layers)}.";
    }

    /// <summary>
    /// Posição aceita pelo AutoCAD. Solid3d e blocos só aceitam matriz ortogonal com escala uniforme (senão: eCannotScaleNonUniformly).
    /// Matrizes do IFC com resíduo numérico (ex.: eixos com produto escalar 3·10⁻⁵, 13 vigas do IFC do SESI) são ortonormalizadas;
    /// se a distorção for real (&gt; 0,1 %), devolve false: o chamador aplica a matriz direto nos vértices.
    /// </summary>
    internal static bool TryUniform(ref Matrix3d xf, out bool corrected)
    {
        corrected = false;
        if (xf.IsUniscaledOrtho()) return true;
        CoordinateSystem3d cs = xf.CoordinateSystem3d;
        double scale = cs.Xaxis.Length;
        if (scale < 1e-12) return false;
        Vector3d x = cs.Xaxis / scale;
        Vector3d yRaw = cs.Yaxis - x * cs.Yaxis.DotProduct(x);
        if (yRaw.Length < 1e-12) return false;
        Vector3d y = yRaw.GetNormal();
        Vector3d z = x.CrossProduct(y);
        if (cs.Zaxis.DotProduct(z) < 0) z = -z;   // espelhamento preservado
        double dev = Math.Max((cs.Xaxis - x * scale).Length, Math.Max((cs.Yaxis - y * scale).Length, (cs.Zaxis - z * scale).Length)) / scale;
        if (dev > 1e-3) return false;
        Matrix3d fixedXf = Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
            cs.Origin, x * scale, y * scale, z * scale);
        if (!fixedXf.IsUniscaledOrtho()) return false;
        xf = fixedXf;
        corrected = true;
        return true;
    }

    /// <summary>Desenha tudo numa transação; devolve null (sem gravar nada) se o usuário cancelar.</summary>
    /// <param name="unit">Unidades do desenho em 1 metro.</param>
    /// <param name="progress">Recebe 70 a 100 e a etapa; deve manter a janela de progresso respondendo.</param>
    /// <param name="baseTransform">Matriz IFC → desenho em metros (IFC vinculado); nula = coordenadas do pacote.</param>
    /// <param name="shows">(nível, tipo IFC) → a peça aparece? As ocultas são desenhadas invisíveis (IFC vinculado); nula = todas aparecem.</param>
    internal static ImportStats? Draw(Database db, ObjectId spaceId, double unit, MeshPackage pkg, ImportChoice choice,
        Action<int, string> progress, Func<bool> cancelled, double[]? baseTransform = null, Func<string, string, bool>? shows = null)
    {
        ImportSettings s = choice.Settings;
        var st = new ImportStats();
        var geoms = pkg.Geometries.ToDictionary(g => g.Id);
        // Blocos só para geometrias usadas por mais de uma instância nesta importação.
        var uses = pkg.Instances.GroupBy(i => i.GeometryId).ToDictionary(g => g.Key, g => g.Count());
        string stem = ImportNaming.Layer("", Path.GetFileNameWithoutExtension(choice.IfcFile));

        using (AcTransaction tr = db.TransactionManager.StartTransaction())
        {
            string kind = s.Geometry == ImportGeometry.Solid ? "sólidos" : "malhas";
            int total = Math.Max(1, pkg.Instances.Count), n = 0;
            var lastPump = Stopwatch.StartNew();
            EnsureRegApp(tr, db);
            var space = (BlockTableRecord)tr.GetObject(spaceId, OpenMode.ForWrite);
            TempSpace = space; TempTr = tr;
            var layers = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            var blocks = new Dictionary<int, ObjectId>();

            foreach (MeshInstance inst in pkg.Instances)
            {
                n++;
                if (lastPump.ElapsedMilliseconds > 150)
                {
                    progress(70 + 30 * n / total, $"Desenhando {kind}: {n} de {total}");
                    lastPump.Restart();
                    if (cancelled()) { TempSpace = null; TempTr = null; tr.Abort(); return null; }
                }
                if (!geoms.TryGetValue(inst.GeometryId, out MeshGeometry? g)) { st.Skipped++; continue; }
                // Cada peça isolada: um erro numa peça não pode mais descartar a importação inteira (antes: eCannotScaleNonUniformly
                // numa viga do IFC do SESI abortava tudo e nada aparecia).
                Entity? ent = null;
                try
                {
                    string layer = LayerName(inst, choice);
                    short? layerColor = s.ColorMode == ImportColorMode.ByStorey && s.LayerMode == ImportLayerMode.ByStorey
                        ? choice.StoreyColors.GetValueOrDefault(inst.StoreyKey, (short)7) : null;
                    EnsureLayer(tr, db, layers, layer, layerColor);
                    st.Layers.Add(layer);
                    Matrix3d xf = ToMatrix(baseTransform == null ? inst.Transform : PlacementMath.Multiply(inst.Transform, baseTransform), unit);
                    bool uniform = TryUniform(ref xf, out bool corrected);
                    if (corrected) st.Orthonormalized++;

                    if (!uniform)
                    {
                        // Escala não uniforme de verdade: a matriz vai direto nos vértices (sem bloco, sem TransformBy).
                        ent = MakeEntity(g, unit, s, st, xf);
                        if (ent == null) { st.Skipped++; continue; }
                        st.Baked++;
                    }
                    else if (s.Blocks && uses[inst.GeometryId] > 1)
                    {
                        if (!blocks.TryGetValue(g.Id, out ObjectId btrId))
                        {
                            Entity? def = MakeEntity(g, unit, s, st);
                            if (def == null) { st.Skipped++; continue; }
                            def.Layer = "0";
                            def.Color = AcColor.FromColorIndex(AcColorMethod.ByBlock, 0);
                            btrId = DefineBlock(tr, db, UniqueBlockName(tr, db, $"IFC_{stem}_{inst.IfcType[3..]}_{g.Id}"), def);
                            blocks[g.Id] = btrId; st.BlockDefs++;
                        }
                        ent = new BlockReference(Point3d.Origin, btrId);
                        st.BlockRefs++;
                    }
                    else
                    {
                        ent = MakeEntity(g, unit, s, st);
                        if (ent == null) { st.Skipped++; continue; }
                    }

                    ent.SetDatabaseDefaults(db);
                    ent.Layer = layer;
                    ApplyColor(ent, inst, choice, layerColor != null);
                    if (uniform) ent.TransformBy(xf);
                    string storeyName = Trim(choice.StoreyNames.GetValueOrDefault(inst.StoreyKey, LinkContents.NoStoreyName));
                    if (shows != null && !shows(storeyName, inst.IfcType)) ent.Visible = false;
                    space.AppendEntity(ent);
                    tr.AddNewlyCreatedDBObject(ent, true);
                    ent.XData = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, RegApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, inst.IfcType),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, inst.GlobalId ?? ""),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, Trim(inst.Name ?? "")),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, storeyName));
                }
                catch (System.Exception ex)
                {
                    st.Failed++;
                    st.FirstError ??= $"{inst.IfcType} {inst.GlobalId}: {ex.Message}";
                    try
                    {
                        if (ent != null && ent.ObjectId.IsValid) { if (!ent.IsErased) ent.Erase(); }
                        else ent?.Dispose();
                    }
                    catch (System.Exception) { }
                }
            }
            progress(100, "Gravando no desenho");
            TempSpace = null; TempTr = null;
            if (cancelled()) { tr.Abort(); return null; }
            tr.Commit();
        }
        return st;
    }

    /// <summary>Cria o Solid3d (ou a malha) a partir dos triângulos, em coordenadas locais da geometria.</summary>
    /// <param name="bake">Matriz aplicada direto nos vértices (escala não uniforme, que o Solid3d não aceita em TransformBy).</param>
    private static Entity? MakeEntity(MeshGeometry g, double unit, ImportSettings s, ImportStats st, Matrix3d? bake = null)
    {
        var pts = new Point3dCollection();
        for (int k = 0; k < g.VertexCount; k++)
        {
            var p = new Point3d(g.Vertices[3 * k] * unit, g.Vertices[3 * k + 1] * unit, g.Vertices[3 * k + 2] * unit);
            pts.Add(bake is Matrix3d m ? p.TransformBy(m) : p);
        }
        var faces = new Int32Collection();
        for (int t = 0; t < g.TriangleCount; t++) { faces.Add(3); faces.Add(g.Triangles[3 * t]); faces.Add(g.Triangles[3 * t + 1]); faces.Add(g.Triangles[3 * t + 2]); }
        var mesh = new SubDMesh();
        try { mesh.SetSubDMesh(pts, faces, 0); }
        catch (System.Exception) { mesh.Dispose(); return null; }

        if (s.Geometry == ImportGeometry.Mesh) { st.Meshes++; return mesh; }
        try
        {
            Solid3d solid = mesh.ConvertToSolid(false, true);
            mesh.Dispose();
            st.Solids++;
            return solid;
        }
        catch (System.Exception)
        {
            // Segunda tentativa com a malha gravada no desenho (algumas versões só convertem objetos do banco de dados).
            if (TempSpace != null && TempTr != null)
            {
                try
                {
                    TempSpace.AppendEntity(mesh);
                    TempTr.AddNewlyCreatedDBObject(mesh, true);
                    Solid3d solid = mesh.ConvertToSolid(false, true);
                    mesh.Erase();
                    st.Solids++;
                    return solid;
                }
                catch (System.Exception)
                {
                    if (!mesh.IsErased && mesh.ObjectId.IsValid) mesh.Erase();
                    if (!s.FailuresAsMesh) return null;
                    // A malha original já está no banco (apagada): cria uma cópia nova para devolver.
                    var copy = new SubDMesh();
                    copy.SetSubDMesh(pts, faces, 0);
                    st.Meshes++; st.FallbackMeshes++;
                    return copy;
                }
            }
            if (s.FailuresAsMesh) { st.Meshes++; st.FallbackMeshes++; return mesh; }
            mesh.Dispose();
            return null;
        }
    }

    // Espaço e transação da importação em andamento (para a conversão em sólido com objeto no banco).
    [ThreadStatic] private static BlockTableRecord? TempSpace;
    [ThreadStatic] private static AcTransaction? TempTr;

    private static Matrix3d ToMatrix(double[] m, double unit) => new(new[]
    {
        m[0], m[4], m[8], m[12] * unit,
        m[1], m[5], m[9], m[13] * unit,
        m[2], m[6], m[10], m[14] * unit,
        0, 0, 0, 1,
    });

    private static string LayerName(MeshInstance i, ImportChoice c) => c.Settings.LayerMode switch
    {
        ImportLayerMode.Single => c.Settings.SingleLayer,
        ImportLayerMode.ByIfcType => ImportNaming.Layer("IFC_", ImportDialog.FriendlyName(i.IfcType)),
        ImportLayerMode.ByIfcLayer => i.IfcLayer != null ? ImportNaming.Layer("IFC_", i.IfcLayer) : ImportNaming.Layer("IFC_", ImportDialog.FriendlyName(i.IfcType)),
        _ => ImportNaming.Layer("IFC_", c.StoreyNames.GetValueOrDefault(i.StoreyKey, "Sem nível")),
    };

    private static void ApplyColor(Entity e, MeshInstance i, ImportChoice c, bool layerCarriesColor)
    {
        switch (c.Settings.ColorMode)
        {
            case ImportColorMode.Single:
                e.Color = AcColor.FromColorIndex(AcColorMethod.ByAci, c.Settings.SingleColor);
                break;
            case ImportColorMode.ByStorey:
                e.Color = layerCarriesColor
                    ? AcColor.FromColorIndex(AcColorMethod.ByLayer, 256)
                    : AcColor.FromColorIndex(AcColorMethod.ByAci, c.StoreyColors.GetValueOrDefault(i.StoreyKey, (short)7));
                break;
            default:
                e.Color = i.Color is { } rgb ? AcColor.FromRgb(rgb[0], rgb[1], rgb[2]) : AcColor.FromColorIndex(AcColorMethod.ByLayer, 256);
                if (i.Transparency > 0.01) e.Transparency = new Autodesk.AutoCAD.Colors.Transparency((byte)Math.Clamp(Math.Round(255 * (1 - i.Transparency)), 0, 255));
                break;
        }
    }

    private static void EnsureLayer(AcTransaction tr, Database db, Dictionary<string, ObjectId> cache, string name, short? color)
    {
        if (cache.ContainsKey(name)) return;
        var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        if (lt.Has(name))
        {
            ObjectId id = lt[name];
            if (color is short c)
            {
                var rec = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                rec.Color = AcColor.FromColorIndex(AcColorMethod.ByAci, c);
            }
            cache[name] = id;
            return;
        }
        lt.UpgradeOpen();
        var ltr = new LayerTableRecord { Name = name, Color = AcColor.FromColorIndex(AcColorMethod.ByAci, color ?? 7) };
        cache[name] = lt.Add(ltr);
        tr.AddNewlyCreatedDBObject(ltr, true);
    }

    private static ObjectId DefineBlock(AcTransaction tr, Database db, string name, Entity content)
    {
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
        var btr = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
        ObjectId id = bt.Add(btr);
        tr.AddNewlyCreatedDBObject(btr, true);
        btr.AppendEntity(content);
        tr.AddNewlyCreatedDBObject(content, true);
        return id;
    }

    private static string UniqueBlockName(AcTransaction tr, Database db, string baseName)
    {
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        string n = ImportNaming.Layer("", baseName);
        if (!bt.Has(n)) return n;
        for (int k = 2; ; k++) if (!bt.Has(n + "_" + k)) return n + "_" + k;
    }

    private static void EnsureRegApp(AcTransaction tr, Database db)
    {
        var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
        if (rat.Has(RegApp)) return;
        rat.UpgradeOpen();
        var r = new RegAppTableRecord { Name = RegApp };
        rat.Add(r);
        tr.AddNewlyCreatedDBObject(r, true);
    }

    /// <summary>Nível, tipo e GlobalId gravados numa peça desenhada; nulo se o objeto não veio de um IFC.</summary>
    internal static (string storey, string type, string id)? Tag(Entity e)
    {
        using ResultBuffer? x = e.GetXDataForApplication(RegApp);
        TypedValue[]? v = x?.AsArray();
        return v is { Length: >= 5 } ? ((string)v[4].Value, (string)v[1].Value, (string)v[2].Value) : null;
    }

    private static string Trim(string s) => s.Length > 250 ? s[..250] : s;
}
