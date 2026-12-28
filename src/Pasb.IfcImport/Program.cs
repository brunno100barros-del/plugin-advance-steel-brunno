using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Pasb.IfcImport.Model;
using Xbim.Common;
using Xbim.Common.Geometry;
using Xbim.Common.XbimExtensions;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.ModelGeometry.Scene;

namespace Pasb.IfcImport;

/// <summary>
/// Pasb.IfcImport.exe — leitura de IFC com a xBIM, fora do AutoCAD.
///   scan    &lt;arquivo.ifc&gt; &lt;saida.json&gt;      tipos, níveis e layers (rápido, sem geometria)
///   convert &lt;pedido.json&gt; &lt;saida.pasbmesh&gt;  malhas trianguladas dos elementos escolhidos
/// Código de saída 0 = ok; 1 = erro (mensagem em stderr). Linhas "PROGRESSO n" em stdout.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            XbimLog.Start();
            if (args.Length == 3 && args[0] == "scan") { File.WriteAllText(args[2], ScanJson.Serialize(Reader.Scan(args[1], Progress.Report)), new UTF8Encoding(false)); return 0; }
            if (args.Length == 3 && args[0] == "convert")
            {
                var req = JsonSerializer.Deserialize<ConvertRequest>(File.ReadAllText(args[1]), ScanJson.Options) ?? throw new InvalidDataException("Pedido vazio.");
                MeshPackage p = Reader.Convert(req, Progress.Report);
                using var fs = File.Create(args[2]);
                p.Write(fs);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--version") { Console.WriteLine("Pasb.IfcImport " + typeof(Program).Assembly.GetName().Version); return 0; }
            Console.Error.WriteLine("Uso: Pasb.IfcImport scan <arquivo.ifc> <saida.json> | convert <pedido.json> <saida.pasbmesh>");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message + (XbimLog.Path is { } log ? " (detalhes em " + log + ")" : ""));
            return 1;
        }
    }
}

/// <summary>Linhas "PROGRESSO &lt;n&gt; &lt;etapa&gt;" em stdout (só quando muda), lidas pelo plugin.</summary>
internal static class Progress
{
    private static int _last = -1;
    private static string _stage = "";
    public static void Report(int pct, string stage)
    {
        pct = Math.Max(Math.Clamp(pct, 0, 100), Math.Max(_last, 0));
        if (pct == _last && stage == _stage) return;
        _last = pct; _stage = stage;
        Console.WriteLine($"PROGRESSO {pct} {stage}");
        Console.Out.Flush();
    }
}

internal static class Reader
{
    private static readonly HashSet<string> Excluded = new(StringComparer.Ordinal) { "IfcOpeningElement", "IfcSpace" };
    private const int MaxGeometryRetries = 20;

    /// <summary>Abre sempre em memória (o banco temporário em disco da xBIM para arquivos grandes é muito mais lento), com progresso.</summary>
    private static IfcStore Open(string file, Action<int, string> progress, int from, int to)
    {
        if (!File.Exists(file)) throw new FileNotFoundException(file + " file was not found");
        long mb = new FileInfo(file).Length / (1024 * 1024);
        progress(from, $"Lendo o arquivo IFC ({mb} MB)");
        return IfcStore.Open(file, null, 1_000_000.0, (pct, _) => progress(from + (to - from) * Math.Clamp(pct, 0, 100) / 100, $"Lendo o arquivo IFC ({mb} MB)"));
    }

    public static IfcScan Scan(string file, Action<int, string> progress)
    {
        using IfcStore model = Open(file, progress, 0, 90);
        progress(92, "Contando níveis e tipos");
        var scan = new IfcScan
        {
            File = file,
            Schema = model.SchemaVersion.ToString(),
            ProjectName = model.Instances.FirstOrDefault<IIfcProject>()?.Name,
            UnitsPerMetre = model.ModelFactors.OneMetre,
        };
        var products = model.Instances.OfType<IIfcProduct>().Where(p => p.Representation != null && p is not IIfcSpatialStructureElement || p is IIfcSpace).ToList();
        foreach (var g in products.GroupBy(p => p.ExpressType.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
            scan.Types.Add(new ScanType { Name = g.Key, Count = g.Count() });

        var counts = products.GroupBy(StoreyKey).ToDictionary(g => g.Key, g => g.Count());
        foreach (IIfcBuildingStorey s in model.Instances.OfType<IIfcBuildingStorey>().OrderBy(s => (double?)s.Elevation ?? double.MaxValue))
            scan.Storeys.Add(new ScanStorey
            {
                Key = s.GlobalId.ToString(), Name = (string?)s.Name ?? "(nível sem nome)",
                Elevation = s.Elevation.HasValue ? (double)s.Elevation.Value : null,
                Count = counts.GetValueOrDefault(s.GlobalId.ToString()),
            });
        if (counts.TryGetValue(MeshInstance.NoStorey, out int loose))
            scan.Storeys.Add(new ScanStorey { Key = MeshInstance.NoStorey, Name = "Sem nível", Count = loose });

        scan.Layers = model.Instances.OfType<IIfcPresentationLayerAssignment>().Select(l => (string)l.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderBy(n => n).ToList();
        if (scan.Storeys.Count == 0) scan.Warnings.Add("O IFC não tem níveis (IfcBuildingStorey).");
        progress(100, "Pronto");
        return scan;
    }

    public static MeshPackage Convert(ConvertRequest req, Action<int, string> progress)
    {
        using IfcStore model = Open(req.IfcFile, progress, 0, 25);
        var pkg = new MeshPackage();
        var types = new HashSet<string>(req.Types, StringComparer.Ordinal);
        var storeys = new HashSet<string>(req.Storeys, StringComparer.Ordinal);
        double k = 1.0 / model.ModelFactors.OneMetre;   // unidades do IFC → metros

        progress(25, "Gerando a geometria (triangulação)");
        pkg.Warnings.AddRange(GeometryRepair.RepairBrokenArcs(model));
        // A xBIM interrompe tudo na primeira peça sem solução; a peça entra sem o recorte que falhou e a geometria é refeita.
        Xbim3DModelContext ctx;
        for (int attempt = 0; ; attempt++)
        {
            ctx = new Xbim3DModelContext(model);
            if (req.SingleThread) ctx.MaxThreads = 1;
            try { ctx.CreateContext((pct, state) => GeometryStage(progress, pct, state?.ToString() ?? ""), !req.WorldCoordinates); break; }
            catch (Exception ex) when (attempt < MaxGeometryRetries && GeometryRepair.TryDropFailedClipping(model, ex, out string w)) { pkg.Warnings.Add(w); }
        }
        progress(85, "Preparando as malhas");
        foreach (IIfcBuildingStorey s in model.Instances.OfType<IIfcBuildingStorey>().OrderBy(s => (double?)s.Elevation ?? double.MaxValue))
            pkg.Storeys.Add(new ScanStorey { Key = s.GlobalId.ToString(), Name = (string?)s.Name ?? "(nível sem nome)", Elevation = s.Elevation.HasValue ? (double)s.Elevation.Value * k : null });
        if (model.Instances.OfType<IIfcSite>().FirstOrDefault() is { } site) pkg.SiteTransform = PlacementMetres(site.ObjectPlacement, k);

        var geomIds = new Dictionary<int, int>();
        var instances = ctx.ShapeInstances().Where(s => s.RepresentationType != XbimGeometryRepresentationType.OpeningsAndAdditionsExcluded).ToList();
        int done = 0, failed = 0;
        foreach (XbimShapeInstance si in instances)
        {
            if (++done % 100 == 0) progress(85 + 14 * done / Math.Max(1, instances.Count), $"Preparando as malhas ({done} de {instances.Count})");
            if (model.Instances[si.IfcProductLabel] is not IIfcProduct p) continue;
            string type = p.ExpressType.Name;
            if (type == "IfcOpeningElement" && !req.IncludeOpenings) continue;
            if (type == "IfcSpace" && !req.IncludeSpaces) continue;
            if (types.Count > 0 && !types.Contains(type)) continue;
            string storey = StoreyKey(p);
            if (storeys.Count > 0 && !storeys.Contains(storey)) continue;

            if (!geomIds.TryGetValue(si.ShapeGeometryLabel, out int gid))
            {
                try
                {
                    IXbimShapeGeometryData g = ctx.ShapeGeometry(si.ShapeGeometryLabel);
                    XbimShapeTriangulation tri = new BinaryReader(new MemoryStream(((IXbimShapeGeometryData)g).ShapeData)).ReadShapeTriangulation();
                    var mg = new MeshGeometry { Id = pkg.Geometries.Count + 1, ReferenceCount = g.ReferenceCount };
                    mg.Vertices = tri.Vertices.SelectMany(v => new[] { v.X * k, v.Y * k, v.Z * k }).ToArray();
                    mg.Triangles = tri.Faces.SelectMany(f => f.Indices).ToArray();
                    if (mg.TriangleCount == 0) { failed++; continue; }
                    pkg.Geometries.Add(mg);
                    gid = mg.Id;
                    geomIds[si.ShapeGeometryLabel] = gid;
                }
                catch (Exception ex) { failed++; pkg.Warnings.Add($"{type} {p.GlobalId}: geometria não lida ({ex.Message})."); continue; }
            }

            XbimMatrix3D m = si.Transformation;
            var inst = new MeshInstance
            {
                GeometryId = gid,
                Transform = new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.OffsetX * k, m.OffsetY * k, m.OffsetZ * k, m.M44 },
                IfcType = type,
                Name = p.Name,
                GlobalId = p.GlobalId.ToString(),
                StoreyKey = storey,
                IfcLayer = p.Representation?.Representations.SelectMany(r => r.LayerAssignments).Select(l => (string)l.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
            };
            (inst.Color, inst.Transparency) = StyleColor(model, si.StyleLabel);
            pkg.Instances.Add(inst);
        }
        if (failed > 0) pkg.Warnings.Insert(0, $"{failed} geometria(s) sem triângulos ou com erro de leitura.");
        progress(100, "Pronto");
        return pkg;
    }

    /// <summary>Posição absoluta (4×4, linhas, translação na última) de um IfcLocalPlacement, em metros.</summary>
    private static double[]? PlacementMetres(IIfcObjectPlacement? placement, double k)
    {
        double[] m = MeshInstance.Identity();
        int guard = 0;
        for (IIfcObjectPlacement? cur = placement; cur != null; )
        {
            if (cur is not IIfcLocalPlacement lp || ++guard > 64) return null;
            m = PlacementMath.Multiply(m, Axis(lp.RelativePlacement, k));
            cur = lp.PlacementRelTo;
        }
        return placement == null ? null : m;
    }

    private static double[] Axis(IIfcAxis2Placement a, double k)
    {
        static double C(IEnumerable<double> v, int i) => v.ElementAtOrDefault(i);
        if (a is IIfcAxis2Placement3D p3)
        {
            var o = p3.Location.Coordinates.Select(c => (double)c).ToArray();
            // O IFC exige Axis e RefDirection juntos; com só um deles, valem os eixos padrão (como na xBIM).
            bool both = p3.Axis != null && p3.RefDirection != null;
            double[] z = both ? p3.Axis!.DirectionRatios.Select(c => (double)c).ToArray() : new double[] { 0, 0, 1 };
            double[] x = both ? p3.RefDirection!.DirectionRatios.Select(c => (double)c).ToArray() : new double[] { 1, 0, 0 };
            return PlacementMath.FromAxes(C(o, 0) * k, C(o, 1) * k, C(o, 2) * k, x, z);
        }
        if (a is IIfcAxis2Placement2D p2)
        {
            var o = p2.Location.Coordinates.Select(c => (double)c).ToArray();
            double[] x = p2.RefDirection != null ? new[] { (double)p2.RefDirection.DirectionRatios[0], (double)p2.RefDirection.DirectionRatios[1], 0 } : new double[] { 1, 0, 0 };
            return PlacementMath.FromAxes(C(o, 0) * k, C(o, 1) * k, 0, x, new double[] { 0, 0, 1 });
        }
        return MeshInstance.Identity();
    }

    /// <summary>
    /// A xBIM informa várias etapas, cada uma de 0 a 100% (às vezes -1/101). Cada etapa recebe uma faixa fixa entre 25% e 85%,
    /// para a barra só avançar; o texto vai em português.
    /// </summary>
    private static void GeometryStage(Action<int, string> progress, int pct, string state)
    {
        (int a, int b, string label) = state switch
        {
            _ when state.StartsWith("Initialise", StringComparison.Ordinal) => (25, 27, "Preparando a geometria"),
            _ when state.Contains("ShapeGeometries") || state.Contains("Creating Geometry") => (27, 65, "Gerando a geometria das peças" + Count(state)),
            _ when state.Contains("MappedItems") => (65, 70, "Peças repetidas" + Count(state)),
            _ when state.Contains("FeatureElements") => (70, 78, "Aberturas e recortes" + Count(state)),
            _ when state.Contains("ProductShapes") => (78, 83, "Posicionando os elementos"),
            _ when state.Contains("Regions") => (83, 85, "Finalizando a geometria"),
            _ => (25, 85, "Gerando a geometria"),
        };
        int p = pct < 0 ? 0 : pct > 100 ? 100 : pct;
        progress(a + (b - a) * p / 100, label);
    }

    private static string Count(string state)
    {
        var m = System.Text.RegularExpressions.Regex.Match(state, @"\((\d+)\s");
        return m.Success ? $" ({m.Groups[1].Value})" : "";
    }

    /// <summary>Nível do elemento: contenção espacial, agregação (peças de um conjunto), hospedeiro da abertura ou espaço.</summary>
    internal static string StoreyKey(IIfcProduct p)
    {
        IIfcObjectDefinition? cur = p;
        for (int guard = 0; cur != null && guard < 32; guard++)
        {
            if (cur is IIfcBuildingStorey st) return st.GlobalId.ToString();
            IIfcObjectDefinition? next = null;
            // No IFC4 qualquer produto pode estar contido num elemento espacial (inclusive IfcSpace).
            if (cur is IIfcProduct prod) next = prod.IsContainedIn;
            if (next == null && cur is IIfcFeatureElementSubtraction op) next = op.VoidsElements?.RelatingBuildingElement;
            next ??= cur.Decomposes.Select(r => r.RelatingObject).FirstOrDefault();
            cur = next;
        }
        return MeshInstance.NoStorey;
    }

    private static (byte[]? rgb, double transparency) StyleColor(IModel model, int styleLabel)
    {
        if (styleLabel <= 0) return (null, 0);
        if (model.Instances[styleLabel] is not IIfcSurfaceStyle ss) return (null, 0);
        IIfcSurfaceStyleShading? sh = ss.Styles.OfType<IIfcSurfaceStyleShading>().FirstOrDefault();
        if (sh?.SurfaceColour is not { } c) return (null, 0);
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        double t = sh.Transparency is { } tr ? (double)tr : 0;
        return (new[] { B(c.Red), B(c.Green), B(c.Blue) }, t);
    }
}
