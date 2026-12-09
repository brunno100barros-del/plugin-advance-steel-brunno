using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pasb.Georeferencing;
using Pasb.Model;
using static Pasb.IfcExport.StepWriter;

namespace Pasb.IfcExport;

/// <summary>Relatório de exportação (IFC-EXPORTER.md, "Validação de saída").</summary>
public sealed class ExportReport
{
    public Dictionary<string, int> ExportedByIfcClass { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> SkippedByCategory { get; } = new(StringComparer.Ordinal);
    public int PropertySets { get; set; }
    public int Properties { get; set; }
    public int PropertiesWithoutValue { get; set; }
    public int GroupsFromJoints { get; set; }
    /// <summary>Peças exportadas com a classe IFC escolhida pelo usuário (XData PASB_CLASSE_IFC).</summary>
    public int ClassOverrides { get; set; }
    public List<string> Limitations { get; } = new();
    public List<string> Warnings { get; } = new();
    public JsonObject? Georeference { get; set; }
    public string GlobalIdPolicy { get; set; } = "";
    /// <summary>Tempo de cada etapa da exportação, em milissegundos (leitura, conversão, IFC, gravação).</summary>
    public Dictionary<string, long> TimingsMs { get; } = new(StringComparer.Ordinal);
}

public sealed record ExportOptions(string ProjectName = "Projeto Advance Steel", string FileName = "modelo.ifc", GeoParameters? Geo = null)
{
    public string SiteName { get; init; } = "Site";
    public string BuildingName { get; init; } = "Building";
    public string StoreyName { get; init; } = "Estrutura";
    /// <summary>Grupos de objetos a exportar (ver <see cref="ObjectGroups"/>); nulo = todos.</summary>
    public IReadOnlySet<string>? IncludedGroups { get; init; }
    /// <summary>
    /// true (padrão): o deslocamento e a rotação vão na posição do IfcSite (as coordenadas do IFC já são as reais; todo visualizador mostra
    /// no lugar certo) e o IfcMapConversion fica neutro. false: posições do modelo e georreferência só no IfcMapConversion
    /// (exige visualizador que leia IfcMapConversion).
    /// </summary>
    public bool GeoInPlacement { get; init; } = true;
}

/// <summary>Grupos de objetos exibidos na janela de exportação e sua relação com as categorias do modelo neutro.</summary>
public static class ObjectGroups
{
    public const string Beams = "beams", Plates = "plates", Bolts = "bolts", Anchors = "anchors", Welds = "welds",
        SpecialParts = "special_parts", Joints = "joints", Others = "others";

    public static readonly string[] All = { Beams, Plates, Bolts, Anchors, Welds, SpecialParts, Joints, Others };

    public static string Of(string category) => category switch
    {
        "beam" => Beams, "plate" => Plates, "bolts" => Bolts, "anchors" => Anchors, "weld" => Welds,
        "special_part" => SpecialParts, "joint" or "connection" or "joint_parameters" => Joints, _ => Others,
    };
}

/// <summary>
/// Exportador IFC4 a partir do modelo neutro. Regras:
/// - Geometria em metros; posições absolutas no sistema do modelo; georreferenciamento por IfcMapConversion.
/// - Corpo: o sólido real do Advance Steel quando lido (BodyGeometry); senão, a geometria paramétrica de reserva.
/// - Exportação completa: todas as propriedades vão para Psets "AS_&lt;ClasseDeclaradora&gt;" com o nome técnico original.
///   Exportação resumida (Info.SummaryProperties): um Pset "PASB_Resumo" com nomes em português e unidades SI (SummaryPset).
/// - Nenhuma geometria é inventada: sem dados suficientes, o elemento sai sem corpo e a limitação vai para o relatório.
/// </summary>
public static class IfcExporter
{
    public static string Export(Extraction x, ExportOptions opt, out ExportReport report)
    {
        var r = new ExportReport();
        report = r;
        var w = new StepWriter();
        double? k = x.Elements.Select(e => e.Geometry?.ModelUnitToMeters).FirstOrDefault(v => v.HasValue);
        if (k is null) r.Warnings.Add("Unidade do desenho não comprovada: geometria não exportada.");

        // ---------- Contexto, unidades, projeto
        int origin = w.Add("IfcCartesianPoint", Point(0, 0, 0));
        int zAxis = w.Add("IfcDirection", Point(0, 0, 1));
        int xAxis = w.Add("IfcDirection", Point(1, 0, 0));
        int wcs = w.Add("IfcAxis2Placement3D", Ref(origin), Ref(zAxis), Ref(xAxis));
        int ctx = w.Add("IfcGeometricRepresentationContext", Null, Str("Model"), "3", Real(1e-5), Ref(wcs), Null);
        int body = w.Add("IfcGeometricRepresentationSubContext", Str("Body"), Str("Model"), Derived, Derived, Derived, Derived, Ref(ctx), Null, Enum("MODEL_VIEW"), Null);
        int axisCtx = w.Add("IfcGeometricRepresentationSubContext", Str("Axis"), Str("Model"), Derived, Derived, Derived, Derived, Ref(ctx), Null, Enum("GRAPH_VIEW"), Null);
        int metre = w.Add("IfcSIUnit", Derived, Enum("LENGTHUNIT"), Null, Enum("METRE"));
        int area = w.Add("IfcSIUnit", Derived, Enum("AREAUNIT"), Null, Enum("SQUARE_METRE"));
        int volume = w.Add("IfcSIUnit", Derived, Enum("VOLUMEUNIT"), Null, Enum("CUBIC_METRE"));
        int kg = w.Add("IfcSIUnit", Derived, Enum("MASSUNIT"), Enum("KILO"), Enum("GRAM"));
        int rad = w.Add("IfcSIUnit", Derived, Enum("PLANEANGLEUNIT"), Null, Enum("RADIAN"));
        int units = w.Add("IfcUnitAssignment", Refs(new[] { metre, area, volume, kg, rad }));
        int project = w.Add("IfcProject", Str(Gid("project")), Null, Str(opt.ProjectName), Null, Null, Null, Null, "(" + Ref(ctx) + ")", Ref(units));

        // ---------- Georreferenciamento (IfcProjectedCRS + IfcMapConversion e/ou posição do IfcSite)
        int sitePlacement = wcs;
        if (opt.Geo is { } geo)
        {
            List<string> errors = Georeferencing.Georeference.Validate(geo);
            if (errors.Count > 0) throw new ArgumentException("Parâmetros de georreferenciamento inválidos: " + string.Join("; ", errors));
            ProjectedCrs crs = Georeferencing.Georeference.ToIfcProjectedCrs(geo);
            MapConversion mc = Georeferencing.Georeference.ToIfcMapConversion(geo);
            int crsId = w.Add("IfcProjectedCRS", Str(crs.Name), Str(crs.Description), Str(crs.GeodeticDatum), Null, Str(crs.MapProjection), Str(crs.MapZone), Ref(metre));
            if (opt.GeoInPlacement)
            {
                // Site = origem do modelo levada às coordenadas reais, com o eixo X girado. Coordenadas do projeto = coordenadas do mapa,
                // por isso o IfcMapConversion é neutro (evita aplicar o deslocamento duas vezes).
                sitePlacement = w.Add("IfcAxis2Placement3D", Ref(w.Add("IfcCartesianPoint", Point(mc.Eastings, mc.Northings, mc.OrthogonalHeight))),
                    Ref(zAxis), Ref(w.Add("IfcDirection", Point(mc.XAxisAbscissa, mc.XAxisOrdinate, 0))));
                w.Add("IfcMapConversion", Ref(ctx), Ref(crsId), Real(0), Real(0), Real(0), Real(1), Real(0), Real(1));
            }
            else
            {
                w.Add("IfcMapConversion", Ref(ctx), Ref(crsId), Real(mc.Eastings), Real(mc.Northings), Real(mc.OrthogonalHeight),
                    Real(mc.XAxisAbscissa), Real(mc.XAxisOrdinate), Real(mc.Scale));
            }
            r.Georeference = new JsonObject
            {
                ["mode"] = geo.Mode.ToString(), ["crs"] = crs.Name, ["zone"] = crs.MapZone,
                ["appliedTo"] = opt.GeoInPlacement ? "IfcSite placement (IfcMapConversion neutro)" : "IfcMapConversion",
                ["eastings"] = mc.Eastings, ["northings"] = mc.Northings, ["orthogonalHeight"] = mc.OrthogonalHeight,
                ["rotationDegrees"] = geo.RotationDegrees, ["xAxisAbscissa"] = mc.XAxisAbscissa, ["xAxisOrdinate"] = mc.XAxisOrdinate,
            };
        }
        else r.Warnings.Add("Sem parâmetros de georreferenciamento: IFC em coordenadas do modelo.");

        // ---------- Estrutura espacial
        int sitePl = w.Add("IfcLocalPlacement", Null, Ref(sitePlacement));
        int site = w.Add("IfcSite", Str(Gid("site")), Null, Str(opt.SiteName), Null, Null, Ref(sitePl), Null, Null, Enum("ELEMENT"), Null, Null, Null, Null, Null);
        int bldPl = w.Add("IfcLocalPlacement", Ref(sitePl), Ref(wcs));
        int building = w.Add("IfcBuilding", Str(Gid("building")), Null, Str(opt.BuildingName), Null, Null, Ref(bldPl), Null, Null, Enum("ELEMENT"), Null, Null, Null);
        int stPl = w.Add("IfcLocalPlacement", Ref(bldPl), Ref(wcs));
        int storey = w.Add("IfcBuildingStorey", Str(Gid("storey")), Null, Str(opt.StoreyName), Null, Null, Ref(stPl), Null, Null, Enum("ELEMENT"), Real(0));
        w.Add("IfcRelAggregates", Str(Gid("agg-project")), Null, Null, Null, Ref(project), "(" + Ref(site) + ")");
        w.Add("IfcRelAggregates", Str(Gid("agg-site")), Null, Null, Null, Ref(site), "(" + Ref(building) + ")");
        w.Add("IfcRelAggregates", Str(Gid("agg-building")), Null, Null, Null, Ref(building), "(" + Ref(storey) + ")");
        int elemPl = w.Add("IfcLocalPlacement", Ref(stPl), Ref(wcs));
        var bodies = new BodyGeometry(w, body);
        var styles = new Styles(w);   // cor da layer de cada peça

        // ---------- Elementos
        var contained = new List<int>();
        var byHandle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<(NeutralElement e, int id)>();
        r.GlobalIdPolicy = "GlobalId derivado do GUID do Advance Steel (GetUniqueId) quando existe; senão, determinístico a partir do handle. " +
                           "A persistência do GetUniqueId entre sessões ainda não foi comprovada.";

        foreach (NeutralElement e in x.Elements)
        {
            if (opt.IncludedGroups is { } groupsIn && e.Category != "internal" && !groupsIn.Contains(ObjectGroups.Of(e.Category)))
            {
                Count(r.SkippedByCategory, "filtrado:" + e.Category);
                continue;
            }
            string gid = ElementGid(e);
            string name = NameOf(e);
            int id;
            string ifcClass = IfcClassOf(e.Category);
            if (e.IfcOverride is { } ov && Overridable(e.Category))
            {
                // Classe escolhida pelo usuário (PASB_CLASSE_IFC): mesma geometria e propriedades, outra entidade/tipo.
                // Todas as classes do catálogo têm os mesmos 9 atributos (IfcOverride.Catalog).
                ifcClass = ov.IfcClass;
                id = w.Add(ov.IfcClass, Str(gid), Null, Str(name), Null, Str(ov.ObjectType ?? e.SourceType), Ref(elemPl),
                    Shape(w, bodies, e, k, body, axisCtx, r, styles.Of(e.LayerColor, e.Layer)), Str(e.SourceHandle), Enum(ov.PredefinedType));
                r.ClassOverrides++;
            }
            else switch (e.Category)
            {
                case "beam":
                    id = w.Add("IfcBeam", Str(gid), Null, Str(name), Null, Str(e.SourceType), Ref(elemPl), Shape(w, bodies, e, k, body, axisCtx, r, styles.Of(e.LayerColor, e.Layer)), Str(e.SourceHandle), Enum("BEAM"));
                    break;
                case "plate":
                    id = w.Add("IfcPlate", Str(gid), Null, Str(name), Null, Str(e.SourceType), Ref(elemPl), Shape(w, bodies, e, k, body, axisCtx, r, styles.Of(e.LayerColor, e.Layer)), Str(e.SourceHandle), Enum("SHEET"));
                    break;
                case "bolts":
                case "anchors":
                {
                    double? d = Dim(e, "diameter", k), l = Dim(e, "length", k);
                    id = w.Add("IfcMechanicalFastener", Str(gid), Null, Str(name), Null, Str(e.SourceType), Ref(elemPl), Shape(w, bodies, e, k, body, axisCtx, r, styles.Of(e.LayerColor, e.Layer)), Str(e.SourceHandle),
                        d is null ? Null : Real(d.Value), l is null ? Null : Real(l.Value), Enum(e.Category == "anchors" ? "ANCHORBOLT" : "BOLT"));
                    break;
                }
                case "weld":
                    id = w.Add("IfcFastener", Str(gid), Null, Str(name), Null, Str(e.SourceType), Ref(elemPl), Null, Str(e.SourceHandle), Enum("WELD"));
                    Note(r, "Soldas exportadas sem corpo (só propriedades e posição no relatório).");
                    break;
                case "joint":
                case "connection":
                case "joint_parameters":
                    id = w.Add("IfcGroup", Str(gid), Null, Str(name), Str("Advance Steel " + e.Category), Str(e.SourceType));
                    groups.Add((e, id));
                    r.GroupsFromJoints++;
                    break;
                case "internal":
                    Count(r.SkippedByCategory, e.Category);
                    continue;
                default:
                {
                    // Peças especiais e outros: corpo real quando existe (ex.: SpecialPart), senão sem corpo.
                    string shape = e.Geometry?.Body is not null ? Shape(w, bodies, e, k, body, axisCtx, r, styles.Of(e.LayerColor, e.Layer)) : Null;
                    id = w.Add("IfcBuildingElementProxy", Str(gid), Null, Str(name), Null, Str(e.SourceType), Ref(elemPl), shape, Str(e.SourceHandle), Enum("NOTDEFINED"));
                    if (shape == Null) Note(r, $"Categoria '{e.Category}' exportada como IfcBuildingElementProxy, sem corpo.");
                    break;
                }
            }
            if (e.SourceHandle is not null) byHandle[e.SourceHandle] = id;
            if (e.Category is not ("joint" or "connection" or "joint_parameters")) contained.Add(id);
            Count(r.ExportedByIfcClass, ifcClass);
            if (x.Info.SummaryProperties)
            {
                r.Properties += SummaryPset.Write(w, e, id, gid, k, metre, kg, area);
                r.PropertySets++;
            }
            else Psets(w, e, id, gid, metre, kg, area, volume, r);
        }

        if (contained.Count > 0)
            w.Add("IfcRelContainedInSpatialStructure", Str(Gid("contained")), Null, Null, Null, Refs(contained), Ref(storey));

        // Ligações: membros = todos os handles referenciados pelas relações do elemento que foram exportados.
        foreach (var (e, gidRef) in groups)
        {
            var members = e.Relationships.Select(rel => byHandle.TryGetValue(rel.TargetHandle, out int m) ? m : 0)
                .Where(m => m != 0 && m != gidRef).Distinct().ToList();
            if (members.Count > 0)
                w.Add("IfcRelAssignsToGroup", Str(Gid("grp-" + e.SourceHandle)), Null, Null, Null, Refs(members), Null, Ref(gidRef));
        }

        foreach (NeutralElement e in x.Elements)
        {
            if (e.Geometry?.Body is not null) continue;   // corpo real: as limitações da geometria paramétrica não se aplicam
            foreach (string lim in e.Geometry?.Limitations ?? new List<string>())
                Note(r, $"{e.Category}: {lim}");
        }
        if (bodies.MapCount > 0)
            Note(r, $"Parafusos e chumbadores: {bodies.MapCount} geometria(s) de parafuso diferente(s), repetidas por IfcMappedItem.");
        if (r.ClassOverrides > 0)
            Note(r, $"{r.ClassOverrides} peça(s) exportada(s) com a classe IFC definida pelo usuário (PASB_CLASSE_IFC).");
        if (styles.Count > 0)
            Note(r, $"Cores: cada peça com a cor da sua layer ({styles.Count} cor(es), IfcSurfaceStyle + IfcStyledItem).");
        else
            Note(r, "Cores: cor das layers não lida; peças sem cor no IFC.");
        foreach (string wmsg in x.Info.Warnings) r.Warnings.Add(wmsg);

        return w.Build(opt.FileName, x.Info.StartedUtc ?? DateTime.UtcNow.ToString("s"));
    }

    // ------------------------------------------------------------------ geometria

    /// <param name="style">IfcSurfaceStyle da cor da layer da peça (nulo = sem cor); aplicada a cada item do corpo.</param>
    private static string Shape(StepWriter w, BodyGeometry bodies, NeutralElement e, double? k, int bodyCtx, int axisCtx, ExportReport r, int? style)
    {
        NeutralGeometry? g = e.Geometry;
        if (g is null || k is null) return Null;
        double s = k.Value;
        double[] P(double[] p) => new[] { p[0] * s, p[1] * s, p[2] * s };
        int Pt(double[] p) => w.Add("IfcCartesianPoint", Point(P(p)));

        // Corpo sólido real do Advance Steel: cortes, recortes, furos, perfis do usuário, cabeça/arruela/porca dos parafusos.
        if (g.Body is { } mesh)
        {
            int? rep = null;
            if (e.Category is "bolts" or "anchors" && g.Kind == "points" && g.Points.Count > 0 && g.Normal is { } bn)
                rep = bodies.MappedBolts(mesh, g.Points, bn, g.XDirection, s, style);
            rep ??= bodies.Tessellation(mesh, s, style);
            var reps = new List<int>();
            if (g.Kind == "axis" && g.Points.Count >= 2)
                reps.Add(w.Add("IfcShapeRepresentation", Ref(axisCtx), Str("Axis"), Str("Curve3D"), "(" + Ref(w.Add("IfcPolyline", Refs(g.Points.Select(Pt)))) + ")"));
            reps.Add(rep.Value);
            Note(r, "Corpo: sólido real do Advance Steel (IfcPolygonalFaceSet), com cortes, recortes, furos, perfis do usuário e parafusos com cabeça, arruelas e porca.");
            return Ref(w.Add("IfcProductDefinitionShape", Null, Null, Refs(reps)));
        }

        switch (g.Kind)
        {
            case "axis" when g.Points.Count >= 2:
            {
                // Sem corpo (ex.: viga composta, cuja forma vem das vigas componentes): sem representação gráfica,
                // para não exibir linhas soltas (pedido do desenvolvedor no Teste 10). As propriedades continuam no IFC.
                if (BeamBody(w, g, s, r, out bool clipped) is not int solid)
                {
                    Note(r, "beam: vigas sem dimensões de seção (ex.: compostas) exportadas sem representação gráfica; forma dada pelas componentes.");
                    return Null;
                }
                Styles.Apply(w, solid, style);
                int pl = w.Add("IfcPolyline", Refs(g.Points.Select(Pt)));
                int axisRep = w.Add("IfcShapeRepresentation", Ref(axisCtx), Str("Axis"), Str("Curve3D"), "(" + Ref(pl) + ")");
                int bodyRep = w.Add("IfcShapeRepresentation", Ref(bodyCtx), Str("Body"), Str(clipped ? "Clipping" : "SweptSolid"), "(" + Ref(solid) + ")");
                return Ref(w.Add("IfcProductDefinitionShape", Null, Null, Refs(new[] { axisRep, bodyRep })));
            }
            case "contour" when g.Points.Count >= 3 && g.Normal is { } n && g.Dimensions.TryGetValue("thickness", out double t):
            {
                double[] p0 = g.Points[0];
                double[] u = Normalize(Sub(g.Points[1], p0));
                double[] wv = Normalize(n);
                double[] v = Cross(wv, u);
                var pts2d = g.Points.Select(p => { double[] d = Sub(p, p0); return w.Add("IfcCartesianPoint", Point(Dot(d, u) * s, Dot(d, v) * s)); }).ToList();
                pts2d.Add(pts2d[0]);
                int pl = w.Add("IfcPolyline", Refs(pts2d));
                int prof = w.Add("IfcArbitraryClosedProfileDef", Enum("AREA"), Null, Ref(pl));
                int pos = w.Add("IfcAxis2Placement3D", Ref(Pt(p0)), Ref(w.Add("IfcDirection", Point(wv))), Ref(w.Add("IfcDirection", Point(u))));
                int dir = w.Add("IfcDirection", Point(0, 0, 1));
                int solid = w.Add("IfcExtrudedAreaSolid", Ref(prof), Ref(pos), Ref(dir), Real(t * s));
                Styles.Apply(w, solid, style);
                Note(r, "plate: extrusão no sentido da normal; o deslocamento por 'Portioning' ainda não é aplicado.");
                int rep = w.Add("IfcShapeRepresentation", Ref(bodyCtx), Str("Body"), Str("SweptSolid"), "(" + Ref(solid) + ")");
                return Ref(w.Add("IfcProductDefinitionShape", Null, Null, "(" + Ref(rep) + ")"));
            }
            case "points" when g.Points.Count > 0 && g.Normal is { } n
                               && g.Dimensions.TryGetValue("diameter", out double dia) && g.Dimensions.TryGetValue("length", out double len):
            {
                double[] wv = Normalize(n);
                double[] u = Normalize(Perpendicular(wv));
                int c2 = w.Add("IfcAxis2Placement2D", Ref(w.Add("IfcCartesianPoint", Point(0, 0))), Null);
                int circle = w.Add("IfcCircleProfileDef", Enum("AREA"), Null, Ref(c2), Real(dia * s / 2));
                int dirZ = w.Add("IfcDirection", Point(0, 0, 1));
                int axisDir = w.Add("IfcDirection", Point(wv));
                int refDir = w.Add("IfcDirection", Point(u));
                var solids = new List<int>();
                foreach (double[] m in g.Points)
                {
                    double[] start = Sub(m, Scale(wv, len / 2));
                    int pos = w.Add("IfcAxis2Placement3D", Ref(Pt(start)), Ref(axisDir), Ref(refDir));
                    int boltSolid = w.Add("IfcExtrudedAreaSolid", Ref(circle), Ref(pos), Ref(dirZ), Real(len * s));
                    Styles.Apply(w, boltSolid, style);
                    solids.Add(boltSolid);
                }
                Note(r, "bolts: corpo simplificado como cilindro (Ø nominal × comprimento), centrado no ponto médio; cabeça e porca não modeladas.");
                int rep = w.Add("IfcShapeRepresentation", Ref(bodyCtx), Str("Body"), Str("SweptSolid"), Refs(solids));
                return Ref(w.Add("IfcProductDefinitionShape", Null, Null, "(" + Ref(rep) + ")"));
            }
            default:
                return Null;
        }
    }

    /// <summary>
    /// Corpo da viga: perfil paramétrico IFC4 extrudado ao longo do eixo, no comprimento físico.
    /// Orientação: profundidade (H) do perfil alinhada ao eixo Z local da viga no Advance Steel (coluna 2 de PhysCSStart),
    /// conforme o Teste 10 (U100 com H ao longo do Z local). Tipos suportados: U e I (I só se as mesmas chaves existirem).
    /// </summary>
    private static int? BeamBody(StepWriter w, NeutralGeometry g, double s, ExportReport r, out bool clipped)
    {
        clipped = false;
        if (!g.Dimensions.TryGetValue("section.H", out double h) || !g.Dimensions.TryGetValue("section.B", out double b)
            || !g.Dimensions.TryGetValue("section.Tw", out double tw) || !g.Dimensions.TryGetValue("section.Tf", out double tf)
            || g.CoordinateSystem is not { } cs || !g.Descriptors.TryGetValue("sectionShape", out string? shape))
            return null;

        double[] a = g.Points[0], bEnd = g.Points[^1];
        double[] dir = Normalize(Sub(bEnd, a));
        // Eixo Y local (coluna 1 da Matrix3d) = sentido em que as mesas do U abrem; Z local = altura (H). Teste 10.
        double[] localY = { cs[0][1], cs[1][1], cs[2][1] };
        double[] flangeDir = Normalize(Sub(localY, Scale(dir, Dot(localY, dir))));
        double e = g.Dimensions.GetValueOrDefault("section.E");
        double r1 = g.Dimensions.GetValueOrDefault("section.R1"), r2 = g.Dimensions.GetValueOrDefault("section.R2");
        string name = g.Descriptors.GetValueOrDefault("profileName") ?? shape;

        int prof;
        int origin2 = w.Add("IfcAxis2Placement2D", Ref(w.Add("IfcCartesianPoint", Point(0, 0))), Null);
        switch (shape)
        {
            case "U":
                prof = w.Add("IfcUShapeProfileDef", Enum("AREA"), Str(name), Ref(origin2), Real(h * s), Real(b * s), Real(tw * s), Real(tf * s),
                    r1 > 0 ? Real(r1 * s) : Null, r2 > 0 ? Real(r2 * s) : Null, Null);
                Note(r, "beam: perfil U paramétrico (IfcUShapeProfileDef), posicionado pelo centroide e com as mesas no sentido do Y local.");
                break;
            case "I":
                prof = w.Add("IfcIShapeProfileDef", Enum("AREA"), Str(name), Ref(origin2), Real(b * s), Real(h * s), Real(tw * s), Real(tf * s),
                    r1 > 0 ? Real(r1 * s) : Null, Null, Null);
                Note(r, "beam: perfil I paramétrico (IfcIShapeProfileDef); nomes das dimensões assumidos iguais aos do perfil U (não testado).");
                break;
            default:
                Note(r, $"beam: tipo de seção '{shape}' sem mapeamento paramétrico; viga exportada só com o eixo.");
                return null;
        }

        // Comprimento físico: offsets positivos encurtam, negativos alongam (Teste 10: coluna 1000 com dEnd −84,5 → 1084,5).
        double offStart = g.Dimensions.GetValueOrDefault("offsetStart"), offEnd = g.Dimensions.GetValueOrDefault("offsetEnd");
        double sysLen = Math.Sqrt(Dot(Sub(bEnd, a), Sub(bEnd, a)));
        double len = sysLen - offStart - offEnd;
        double[] pStart = Add(a, Scale(dir, offStart));             // ponto físico inicial, sobre o eixo
        double[] pEnd = Add(pStart, Scale(dir, len));

        // Posição da seção: o eixo do Advance Steel passa pelo centroide (E a partir das costas da alma);
        // o IFC posiciona o perfil U no centro da caixa. Deslocamento = (B/2 − E) no sentido das mesas.
        double[] center = shape == "U" ? Scale(flangeDir, b / 2 - e) : new double[3];
        int pos = w.Add("IfcAxis2Placement3D", Ref(w.Add("IfcCartesianPoint", Point(Scale(Add(pStart, center), s)))),
            Ref(w.Add("IfcDirection", Point(dir))), Ref(w.Add("IfcDirection", Point(flangeDir))));
        int solid = w.Add("IfcExtrudedAreaSolid", Ref(prof), Ref(pos), Ref(w.Add("IfcDirection", Point(0, 0, 1))), Real(len * s));

        // Cortes de serra (chanfros) nas pontas — regra conferida nos 8 cantos do Portal.dwg (Teste 10):
        // - correspondência início/fim do corte: normal = (Start↔ponto inicial, End↔ponto final); seção espelhada = invertida;
        // - ângulo efetivo θ' = −ângulo no "Start" do corte e +ângulo no "End";
        // - superfície do corte: s(t) = s0 − t·tan θ', t medido a partir do eixo no sentido das mesas (t ∈ [−E, B−E]),
        //   s medido para fora a partir da ponta física, com s0 escolhido para que o ponto mais avançado fique na ponta física.
        bool mirrored = g.Descriptors.GetValueOrDefault("mirrored") == "true";
        double sawStart = g.Dimensions.GetValueOrDefault("saw.flangeAngleAtStart"), sawEnd = g.Dimensions.GetValueOrDefault("saw.flangeAngleAtEnd");
        double angleAtA = mirrored ? sawEnd : -sawStart;   // ângulo efetivo na ponta "a" (início do eixo)
        double angleAtB = mirrored ? -sawStart : sawEnd;   // ângulo efetivo na ponta "b" (fim do eixo)
        double tMin = shape == "U" ? -e : -b / 2, tMax = shape == "U" ? b - e : b / 2;
        int result = solid;
        foreach (var (endPoint, outward, theta) in new[] { (pStart, Scale(dir, -1), angleAtA), (pEnd, dir, angleAtB) })
        {
            if (Math.Abs(theta) < 1e-6) continue;
            double tan = Math.Tan(theta * Math.PI / 180);
            double s0 = tan > 0 ? tMin * tan : tMax * tan;       // max_t (s0 − t·tan) = 0
            double[] planePoint = Add(endPoint, Scale(outward, s0));
            double[] normal = Normalize(Add(outward, Scale(flangeDir, tan)));
            int plane = w.Add("IfcPlane", Ref(w.Add("IfcAxis2Placement3D", Ref(w.Add("IfcCartesianPoint", Point(Scale(planePoint, s)))),
                Ref(w.Add("IfcDirection", Point(normal))), Null)));
            int half = w.Add("IfcHalfSpaceSolid", Ref(plane), Bool(false));
            result = w.Add("IfcBooleanClippingResult", Enum("DIFFERENCE"), Ref(result), Ref(half));
            clipped = true;
        }
        if (g.Dimensions.GetValueOrDefault("saw.webAngleAtStart") != 0 || g.Dimensions.GetValueOrDefault("saw.webAngleAtEnd") != 0)
            Note(r, "beam: ângulos de corte na alma (webAngle) ainda não aplicados.");
        Note(r, "beam: cortes de serra das mesas aplicados por planos (IfcBooleanClippingResult); outras features (recortes, furos) não modeladas.");
        return result;
    }

    private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };

    private static double? Dim(NeutralElement e, string name, double? k) =>
        k is not null && e.Geometry?.Dimensions.TryGetValue(name, out double d) == true ? d * k.Value : null;

    private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
    private static double[] Scale(double[] a, double f) => new[] { a[0] * f, a[1] * f, a[2] * f };
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
    private static double[] Normalize(double[] a) { double l = Math.Sqrt(Dot(a, a)); return l > 0 ? Scale(a, 1 / l) : new double[] { 0, 0, 1 }; }
    private static double[] Perpendicular(double[] w) => Math.Abs(w[0]) < 0.9 ? Cross(w, new double[] { 1, 0, 0 }) : Cross(w, new double[] { 0, 1, 0 });

    // ------------------------------------------------------------------ propriedades

    private static void Psets(StepWriter w, NeutralElement e, int elementId, string gid, int metre, int kg, int area, int volume, ExportReport r)
    {
        // Identificação de origem também vira propriedade (rastreabilidade).
        var groupsByClass = e.Properties.GroupBy(p => p.DeclaringType).OrderBy(g => g.Key, StringComparer.Ordinal);
        var psetIds = new List<int>();
        var origin = new List<int>
        {
            w.Add("IfcPropertySingleValue", Str("SourceHandle"), Null, Typed("IfcIdentifier", e.SourceHandle), Null),
            w.Add("IfcPropertySingleValue", Str("SourceType"), Null, Typed("IfcIdentifier", e.SourceType), Null),
            w.Add("IfcPropertySingleValue", Str("SourceUniqueId"), Null, Typed("IfcIdentifier", e.SourceUniqueId), Null),
            w.Add("IfcPropertySingleValue", Str("Category"), Null, Typed("IfcLabel", e.Category), Null),
            w.Add("IfcPropertySingleValue", Str("NeutralStatus"), Null, Typed("IfcLabel", e.Status.ToString()), Null),
        };
        if (e.IfcOverride is { } ov && Overridable(e.Category))
            origin.Add(w.Add("IfcPropertySingleValue", Str("IfcClassOverride"), Str("Classe IFC definida pelo usuário (PASB_CLASSE_IFC); padrão: " + IfcClassOf(e.Category)),
                Typed("IfcLabel", ov.ToString()), Null));
        psetIds.Add(w.Add("IfcPropertySet", Str(IfcGuid.Compress(IfcGuid.FromName(gid + "/AS_Origin"))), Null, Str("AS_Origin"), Null, Refs(origin)));
        r.Properties += origin.Count;

        foreach (var g in groupsByClass)
        {
            var props = new List<int>();
            foreach (NeutralProperty p in g)
            {
                string pname = p.TechnicalName + (p.Argument is null ? "" : "(" + p.Argument + ")");
                string desc = p.Status + (p.Unit is null ? "" : "; unidade: " + p.Unit) + (p.Error is null ? "" : "; " + p.Error);
                string value = ValueOf(p);
                if (value == Null) r.PropertiesWithoutValue++;
                props.Add(w.Add("IfcPropertySingleValue", Str(pname), Str(desc), value, Null));
                if (p.NormalizedValue is double nv && double.IsFinite(nv) && UnitRef(p.NormalizedUnit, metre, kg, area, volume) is int u)
                    props.Add(w.Add("IfcPropertySingleValue", Str(pname + " [SI]"), Str("Normalizado a partir de " + p.Unit), Typed("IfcReal", nv), Ref(u)));
            }
            r.Properties += props.Count;
            string psetName = "AS_" + g.Key;
            psetIds.Add(w.Add("IfcPropertySet", Str(IfcGuid.Compress(IfcGuid.FromName(gid + "/" + psetName))), Null, Str(psetName), Null, Refs(props)));
        }
        r.PropertySets += psetIds.Count;
        foreach (int ps in psetIds)
            w.Add("IfcRelDefinesByProperties", Str(IfcGuid.Compress(IfcGuid.FromName(gid + "/rel/" + ps))), Null, Null, Null, "(" + Ref(elementId) + ")", Ref(ps));
    }

    private static int? UnitRef(string? unit, int metre, int kg, int area, int volume) => unit switch
    {
        "m" => metre, "kg" => kg, "m2" => area, "m3" => volume, _ => null,
    };

    /// <summary>Valor IFC tipado, sem perda: texto, número, booleano; estruturas como JSON em IfcText.</summary>
    private static string ValueOf(NeutralProperty p)
    {
        if (p.Status is PropertyStatus.Null or PropertyStatus.Unavailable or PropertyStatus.ReadError || p.RawValue is null) return Null;
        switch (p.RawValue)
        {
            case JsonValue v when v.TryGetValue(out bool b): return "IFCBOOLEAN(" + Bool(b) + ")";
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out long l) && !v.ToJsonString().Contains('.'):
                return "IFCINTEGER(" + Int(l) + ")";
            case JsonValue v when v.TryGetValue(out double d) && double.IsFinite(d): return Typed("IfcReal", d);
            case JsonValue v when v.TryGetValue(out string? s): return Typed("IfcText", s);
            case JsonObject o when o.Count == 2 && o["name"] is JsonValue nm && o["value"] is JsonValue:
                return Typed("IfcLabel", nm.ToString() + " (" + o["value"]!.ToJsonString() + ")");
            default: return Typed("IfcText", p.RawValue.ToJsonString());
        }
    }

    private static string Typed(string ifcType, string? s) => s is null ? Null : ifcType.ToUpperInvariant() + "(" + Str(s) + ")";
    private static string Typed(string ifcType, double d) => ifcType.ToUpperInvariant() + "(" + Real(d) + ")";

    // ------------------------------------------------------------------ utilidades

    /// <summary>Categorias cuja classe IFC o usuário pode trocar: peças físicas (não ligações, soldas nem objetos internos).</summary>
    internal static bool Overridable(string category) => IfcOverride.Overridable(category);

    private static string IfcClassOf(string category) => category switch
    {
        "beam" => "IfcBeam", "plate" => "IfcPlate", "bolts" or "anchors" => "IfcMechanicalFastener", "weld" => "IfcFastener",
        "joint" or "connection" or "joint_parameters" => "IfcGroup", _ => "IfcBuildingElementProxy",
    };

    private static string ElementGid(NeutralElement e) =>
        IfcGuid.Compress(Guid.TryParse(e.SourceUniqueId, out Guid g) ? g : IfcGuid.FromName("AS:" + e.SourceHandle + ":" + e.InternalId));

    private static string Gid(string name) => IfcGuid.Compress(IfcGuid.FromName("PASB:" + name));

    private static string NameOf(NeutralElement e)
    {
        string? Prop(string key) => e.Properties.FirstOrDefault(p => p.Key == key && p.Status == PropertyStatus.Read)?.RawValue?.ToString();
        string? n = Prop("AtomicElement.Denotation") ?? Prop("Beam.ProfSectionName");
        return string.IsNullOrWhiteSpace(n) ? $"{e.SourceType} {e.SourceHandle}" : $"{n} {e.SourceHandle}";
    }

    private static void Count(Dictionary<string, int> d, string key) => d[key] = d.GetValueOrDefault(key) + 1;

    private static void Note(ExportReport r, string msg) { if (!r.Limitations.Contains(msg)) r.Limitations.Add(msg); }
}
