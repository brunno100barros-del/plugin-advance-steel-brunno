using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Pasb.Georeferencing;
using Pasb.IfcExport;
using Pasb.Model;

int failed = 0, passed = 0;
void Run(string name, Action t)
{
    try { t(); passed++; Console.WriteLine("ok    " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FALHA " + name + ": " + ex.Message); }
}
void True(bool c, string what) { if (!c) throw new Exception(what); }

const string Run1 = """{"tool":"PASB Diagnostics","insunits":"Millimeters","transactionMode":"write-discarded","startedUtc":"2026-11-20T10:00:00Z"}""";
const string Plate = """{"handle":"C7","uniqueId":"8acce620-b3c0-4c40-9dd0-2cb000b8bcbf","clrType":"Autodesk.AdvanceSteel.Modelling.Plate","inheritance":["Plate","PlateBase","MainAlias","AtomicElement","ActiveConstructionElement","ConstructionElement","FilerObject"],"properties":[{"technicalName":"GetBaseContourPolygon","declaringType":"PlateBase","argument":"0","source":"method","dataType":"P","status":"Read","rawValue":[[0,0,0],[196,0,0],[196,100,0],[0,100,0]]},{"technicalName":"PlateNormal","declaringType":"PlateBase","source":"getter","dataType":"V","status":"Read","rawValue":[0,0,1]},{"technicalName":"Thickness","declaringType":"PlateBase","source":"getter","dataType":"System.Double","status":"Read","rawValue":4.75},{"technicalName":"Material","declaringType":"AtomicElement","source":"getter","dataType":"System.String","status":"Read","rawValue":"Aço çã 'x'"},{"technicalName":"Note","declaringType":"AtomicElement","source":"getter","dataType":"System.String","status":"Empty","rawValue":""},{"technicalName":"Camber","declaringType":"AtomicElement","source":"getter","dataType":"X","status":"Null","rawValue":null},{"technicalName":"IsMainPart","declaringType":"AtomicElement","source":"getter","dataType":"System.Boolean","status":"Read","rawValue":true},{"technicalName":"NumberOfHoles","declaringType":"AtomicElement","source":"getter","dataType":"System.Int32","status":"Read","rawValue":4},{"technicalName":"GetWeight","declaringType":"PlateBase","source":"method","dataType":"System.Double","status":"Read","rawValue":730.835}]}""";
const string Bolt = """{"handle":"C9","clrType":"Autodesk.AdvanceSteel.Modelling.FinitRectScrewBoltPattern","inheritance":["FinitRectScrewBoltPattern","CountableScrewBoltPattern","ScrewBoltPattern","BoltPattern","AtomicElement","FilerObject"],"properties":[{"technicalName":"GetMidpoints","declaringType":"BoltPattern","source":"method","dataType":"P","status":"Read","rawValue":[[30,30,2],[160,30,2]]},{"technicalName":"Normal","declaringType":"BoltPattern","source":"getter","dataType":"V","status":"Read","rawValue":[0,0,1]},{"technicalName":"ScrewDiameter","declaringType":"ScrewBoltPattern","source":"getter","dataType":"System.Double","status":"Read","rawValue":12},{"technicalName":"ScrewLength","declaringType":"ScrewBoltPattern","source":"getter","dataType":"System.Double","status":"Read","rawValue":35}]}""";
const string Joint = """{"handle":"CB","clrType":"Autodesk.AdvanceSteel.ConstructionTypes.ConnectionConstructionObject","inheritance":["ConnectionConstructionObject","PassiveConstructionObject","ConstructionElement","FilerObject"],"properties":[{"technicalName":"Drivers","declaringType":"PassiveConstructionObject","source":"getter","dataType":"L","status":"Read","rawValue":[{"handle":"C7"},{"handle":"C9"}]}]}""";
const string Internal = """{"handle":"83","openError":{"type":"X","message":"null"},"identification":{"autocadClass":"AstCounter"}}""";

Extraction x = DiagnosticImporter.Import(Run1, new[] { Plate, Bolt, Joint, Internal });
var geo = new GeoParameters(GeoMode.SirgasUtm, new Point3(0, 0, 0), new Point3(500_000, 7_400_000, 800), 30, 0.001, 22, Hemisphere.South);
string ifc = IfcExporter.Export(x, new ExportOptions(Geo: geo), out ExportReport rep);

Run("cabeçalho e esquema IFC4", () =>
{
    True(ifc.StartsWith("ISO-10303-21;"), "início"); True(ifc.Contains("FILE_SCHEMA(('IFC4'));"), "schema");
    True(ifc.TrimEnd().EndsWith("END-ISO-10303-21;"), "fim");
});
Run("integridade: toda referência #n existe e ids são sequenciais", () =>
{
    var defined = new HashSet<int>(Regex.Matches(ifc, @"^#(\d+)=", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)));
    True(defined.Count > 0 && defined.Max() == defined.Count, "sequência");
    foreach (Match m in Regex.Matches(ifc, @"(?<!^)#(\d+)", RegexOptions.Multiline))
        True(defined.Contains(int.Parse(m.Groups[1].Value)), "referência inexistente #" + m.Groups[1].Value);
});
Run("parênteses balanceados em cada entidade", () =>
{
    foreach (string line in ifc.Split('\n').Where(l => l.StartsWith('#')))
    {
        string noStr = Regex.Replace(line, "'(?:[^']|'')*'", "''");
        True(noStr.Count(c => c == '(') == noStr.Count(c => c == ')'), "desbalanceado: " + line);
    }
});
Run("classes IFC por categoria; interno ignorado", () =>
{
    True(ifc.Contains("=IFCPLATE("), "chapa"); True(ifc.Contains("=IFCMECHANICALFASTENER("), "parafuso");
    True(ifc.Contains("=IFCGROUP("), "ligação"); True(rep.SkippedByCategory["internal"] == 1, "interno");
});
Run("georreferenciamento IfcProjectedCRS + IfcMapConversion", () =>
{
    True(ifc.Contains("=IFCPROJECTEDCRS('EPSG:31982'"), "CRS"); True(ifc.Contains("=IFCMAPCONVERSION("), "map conversion");
    True(rep.Georeference!["zone"]!.ToString() == "22S", "zona no relatório");
});
Run("coordenadas reais aplicadas na posição do IfcSite (padrão) e IfcMapConversion neutro", () =>
{
    True(ifc.Contains("=IFCCARTESIANPOINT((500000.,7400000.,800.));"), "origem do site em E,N,H");
    string cos = StepWriter.Real(Math.Cos(Math.PI / 6)), sin = StepWriter.Real(Math.Sin(Math.PI / 6));
    True(ifc.Contains($"=IFCDIRECTION(({cos},{sin},0.));"), "eixo X girado 30°");
    True(Regex.IsMatch(ifc, @"=IFCMAPCONVERSION\(#\d+,#\d+,0\.,0\.,0\.,1\.,0\.,1\.\);"), "map conversion neutro");
    True(Regex.IsMatch(ifc, @"=IFCSITE\([^;]*#(\d+),\$,\$,\.ELEMENT\."), "site com posição");
});
Run("caso real do teste: ponto base (-84,5; -50) → (493031,442; 2998,078; 23,02)", () =>
{
    var g = new GeoParameters(GeoMode.LocalXyz, new Point3(-84.5, -50, 0), new Point3(493031.442, 2998.078, 23.02), 0, 0.001, LocalCrsName: "Obra");
    string s = IfcExporter.Export(x, new ExportOptions(Geo: g), out _);
    True(s.Contains("=IFCCARTESIANPOINT((493031.5265,2998.128,23.02));"), "origem do site");
    // Conferência: origem do site + ponto base (em m) = coordenada real digitada.
    True(Math.Abs(493031.5265 + (-84.5 * 0.001) - 493031.442) < 1e-9 && Math.Abs(2998.128 + (-50 * 0.001) - 2998.078) < 1e-9, "ponto base cai na coordenada real");
});
Run("modo antigo: só IfcMapConversion, site na origem", () =>
{
    string s = IfcExporter.Export(x, new ExportOptions(Geo: geo) { GeoInPlacement = false }, out ExportReport r3);
    True(Regex.IsMatch(s, @"=IFCMAPCONVERSION\(#\d+,#\d+,500000\.,7400000\.,800\.,"), "map conversion com valores");
    True(!s.Contains("((500000.,7400000.,800.))"), "site não deslocado");
    True(r3.Georeference!["appliedTo"]!.ToString() == "IfcMapConversion", "relatório");
});
Run("propriedades preservadas com tipos e estados", () =>
{
    True(ifc.Contains("IFCLABEL('AS_Origin')") || ifc.Contains("'AS_Origin'"), "pset origem");
    True(ifc.Contains("'AS_AtomicElement'") && ifc.Contains("'AS_PlateBase'"), "psets por classe");
    True(ifc.Contains("IFCBOOLEAN(.T.)"), "booleano"); True(ifc.Contains("IFCINTEGER(4)"), "inteiro");
    True(ifc.Contains("IFCTEXT('')"), "vazio como texto vazio");
    True(Regex.IsMatch(ifc, @"IFCPROPERTYSINGLEVALUE\('Camber','Null',\$,\$\)"), "nulo sem valor");
    True(ifc.Contains(@"\X2\00E700E3\X0\") && ifc.Contains("''x''"), "acentos e aspas escapados");
    True(ifc.Contains("'GetWeight [SI]'"), "valor normalizado em kg");
});
Run("geometria: chapa extrudada e cilindros dos parafusos", () =>
{
    True(ifc.Contains("=IFCARBITRARYCLOSEDPROFILEDEF("), "perfil da chapa");
    True(Regex.Matches(ifc, "=IFCEXTRUDEDAREASOLID\\(").Count == 3, "1 chapa + 2 parafusos");
    True(ifc.Contains("IFCCIRCLEPROFILEDEF(.AREA.,$,") && ifc.Contains(",0.006);"), "raio 6 mm em m");
});
Run("ligação agrupa os membros exportados", () => True(ifc.Contains("=IFCRELASSIGNSTOGROUP("), "grupo"));
Run("GlobalId: 22 caracteres; ida e volta do GUID", () =>
{
    var g = Guid.Parse("8acce620-b3c0-4c40-9dd0-2cb000b8bcbf");
    string c = IfcGuid.Compress(g);
    True(c.Length == 22 && IfcGuid.Expand(c) == g, "ida e volta");
    True(ifc.Contains("'" + c + "'"), "GlobalId da chapa vem do GUID do Advance Steel");
    True(IfcGuid.FromName("a") == IfcGuid.FromName("a") && IfcGuid.FromName("a") != IfcGuid.FromName("b"), "determinístico");
});
Run("reais no formato STEP", () =>
{
    True(StepWriter.Real(1) == "1." && StepWriter.Real(1.5) == "1.5" && StepWriter.Real(1e-5) == "1.E-05", "formatos");
});
Run("sem georreferenciamento: aviso e sem CRS", () =>
{
    string s = IfcExporter.Export(x, new ExportOptions(), out ExportReport r2);
    True(!s.Contains("IFCMAPCONVERSION") && r2.Warnings.Any(w => w.Contains("georreferenciamento")), "aviso");
});

// ------------------------------------------------------------------ corpo sólido real (0.14.0)

// Cubo de lado 2h centrado em c, com vértices a partir de "offset"; se hole, a face de cima tem um furo quadrado.
static (List<double> v, List<string> f) Cube(double cx, double cy, double cz, double h, int offset, bool hole = false)
{
    var v = new List<double>();
    foreach (var (dx, dy, dz) in new[] { (-1, -1, -1), (1, -1, -1), (1, 1, -1), (-1, 1, -1), (-1, -1, 1), (1, -1, 1), (1, 1, 1), (-1, 1, 1) })
        v.AddRange(new[] { cx + dx * h, cy + dy * h, cz + dz * h });
    int o = offset;
    string L(params int[] i) => "[" + string.Join(",", i.Select(k => k + o)) + "]";
    var f = new List<string> { "[" + L(0, 3, 2, 1) + "]", "[" + L(0, 1, 5, 4) + "]", "[" + L(1, 2, 6, 5) + "]", "[" + L(2, 3, 7, 6) + "]", "[" + L(3, 0, 4, 7) + "]" };
    if (hole)
    {
        foreach (var (dx, dy) in new[] { (-0.5, -0.5), (0.5, -0.5), (0.5, 0.5), (-0.5, 0.5) }) v.AddRange(new[] { cx + dx * h, cy + dy * h, cz + h });
        f.Add("[" + L(4, 5, 6, 7) + "," + L(11, 10, 9, 8) + "]");
    }
    else f.Add("[" + L(4, 5, 6, 7) + "]");
    return (v, f);
}
static string BodyProp(params (List<double> v, List<string> f)[] parts) =>
    """{"technicalName":"GetModeler","declaringType":"AtomicElement","argument":"kDetailed","source":"method","dataType":"J","status":"Read","rawValue":{"v":[""" +
    string.Join(",", parts.SelectMany(p => p.v).Select(d => d.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "],\"f\":[" + string.Join(",", parts.SelectMany(p => p.f)) + "]}}";
void Integrity(string s)
{
    var defined = new HashSet<int>(Regex.Matches(s, @"^#(\d+)=", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)));
    True(defined.Count > 0 && defined.Max() == defined.Count, "sequência");
    foreach (Match m in Regex.Matches(s, @"(?<!^)#(\d+)", RegexOptions.Multiline))
        True(defined.Contains(int.Parse(m.Groups[1].Value)), "referência inexistente #" + m.Groups[1].Value);
    foreach (string line in s.Split('\n').Where(l => l.StartsWith('#')))
    {
        string noStr = Regex.Replace(line, "'(?:[^']|'')*'", "''");
        True(noStr.Count(c => c == '(') == noStr.Count(c => c == ')'), "desbalanceado: " + line);
    }
}

string PlateWithBody = Plate.Replace("\"properties\":[", "\"properties\":[" + BodyProp(Cube(98, 50, 2.375, 2.375, 0, hole: true)) + ",");
string BoltWithBody = Bolt.Replace("\"properties\":[", "\"properties\":[" + BodyProp(Cube(30, 30, 2, 5, 0), Cube(160, 30, 2, 5, 8)) + ",");
Extraction xb = DiagnosticImporter.Import(Run1, new[] { PlateWithBody, BoltWithBody, Joint });
string ifcB = IfcExporter.Export(xb, new ExportOptions(), out ExportReport repB);

Run("corpo real: chapa como IfcPolygonalFaceSet, com furo; sem extrusão paramétrica", () =>
{
    Integrity(ifcB);
    True(ifcB.Contains("=IFCPOLYGONALFACESET(") && ifcB.Contains("=IFCCARTESIANPOINTLIST3D("), "face set");
    True(!ifcB.Contains("=IFCINDEXEDPOLYGONALFACEWITHVOIDS(") && Regex.Matches(ifcB, @"=IFCINDEXEDPOLYGONALFACE\(").Count > 12, "face com furo triangulada");
    True(ifcB.Contains("'Tessellation'"), "tipo de representação");
    True(!ifcB.Contains("=IFCARBITRARYCLOSEDPROFILEDEF("), "sem contorno extrudado");
    True(Regex.IsMatch(ifcB, @"\(0\.0956[23],0\.0476[23],0\.\)"), "vértice em metros, 5 casas");
    True(!repB.Limitations.Any(l => l.Contains("Contorno externo apenas")), "limitação paramétrica não se aplica");
});
Run("corpo real: parafusos iguais viram 1 IfcRepresentationMap e 2 IfcMappedItem", () =>
{
    True(Regex.Matches(ifcB, "=IFCREPRESENTATIONMAP\\(").Count == 1, "uma geometria de parafuso");
    True(Regex.Matches(ifcB, "=IFCMAPPEDITEM\\(").Count == 2, "dois parafusos");
    True(ifcB.Contains("'MappedRepresentation'"), "representação mapeada");
    True(ifcB.Contains("=IFCCARTESIANPOINT((0.16,0.03,0.002));"), "posição do 2º parafuso (ponto médio, m)");
    True(!ifcB.Contains("=IFCCIRCLEPROFILEDEF("), "sem cilindro simplificado");
});
Run("corpo real: separação desigual volta ao corpo inteiro", () =>
{
    // Três pontos médios para dois cubos: um "parafuso" fica sem faces; usa o corpo inteiro, sem mapeamento.
    string three = BoltWithBody.Replace("[[30,30,2],[160,30,2]]", "[[30,30,2],[160,30,2],[95,500,2]]");
    string s = IfcExporter.Export(DiagnosticImporter.Import(Run1, new[] { three }), new ExportOptions(), out _);
    Integrity(s);
    True(!s.Contains("=IFCMAPPEDITEM(") && s.Contains("=IFCPOLYGONALFACESET("), "corpo inteiro");
});

const string RunSummary = """{"tool":"PASB Diagnostics","insunits":"Millimeters","transactionMode":"write-discarded","readProfile":"export-summary","startedUtc":"2026-11-20T10:00:00Z"}""";
string PlateSummary = Plate.Replace("\"properties\":[", "\"properties\":[" +
    """{"technicalName":"GetSinglePartPositionNumber","declaringType":"AtomicElement","source":"method","dataType":"System.String","status":"Read","rawValue":"p12"},""" +
    """{"technicalName":"GetPhysLengthAndWidth","declaringType":"PlateBase","source":"method","dataType":"J","status":"Read","rawValue":{"dLength":196,"dWidth":100}},""" +
    """{"technicalName":"GetPaintArea","declaringType":"PlateBase","source":"method","dataType":"System.Double","status":"Read","rawValue":41000},""");
Extraction xs = DiagnosticImporter.Import(RunSummary, new[] { PlateSummary, Bolt, Joint });
string ifcS = IfcExporter.Export(xs, new ExportOptions(), out ExportReport repS);

Run("resumida: só o Pset PASB_Resumo, com nomes e unidades SI", () =>
{
    Integrity(ifcS);
    True(xs.Info.SummaryProperties && xs.Info.Warnings.Any(w => w.Contains("resumida")), "modo e aviso");
    True(ifcS.Contains("'PASB_Resumo'") && !ifcS.Contains("'AS_AtomicElement'") && !ifcS.Contains("'AS_Origin'"), "só o resumo");
    True(ifcS.Contains(@"'Tipo de a\X2\00E7\X0\o',$,IFCLABEL("), "tipo de aço");
    True(ifcS.Contains("'Peso total',$,IFCMASSMEASURE(0.730835)"), "peso em kg");
    True(ifcS.Contains("'Espessura',$,IFCLENGTHMEASURE(0.00475)"), "espessura em m");
    True(ifcS.Contains("'Comprimento',$,IFCLENGTHMEASURE(0.196)") && ifcS.Contains("'Largura',$,IFCLENGTHMEASURE(0.1)"), "dimensões da chapa");
    True(ifcS.Contains(@"'\X2\00C1\X0\rea de pintura',$,IFCAREAMEASURE(0.041)"), "área de pintura em m²");
    True(ifcS.Contains(@"'Marca da pe\X2\00E7\X0\a',$,IFCLABEL('p12')"), "marca");
    True(ifcS.Contains(@"'Di\X2\00E2\X0\metro',$,IFCLENGTHMEASURE(0.012)"), "diâmetro do parafuso");
    True(repS.PropertySets == 3, "um Pset por elemento");
});

// ------------------------------------------------------------------ faces com furos trianguladas (0.14.1)

static double TriArea(double[][] P, int a, int b, int c)
{
    double[] u = { P[b][0] - P[a][0], P[b][1] - P[a][1], P[b][2] - P[a][2] }, v = { P[c][0] - P[a][0], P[c][1] - P[a][1], P[c][2] - P[a][2] };
    double x = u[1] * v[2] - u[2] * v[1], y = u[2] * v[0] - u[0] * v[2], z = u[0] * v[1] - u[1] * v[0];
    return Math.Sqrt(x * x + y * y + z * z) / 2;
}
// Quadrado 1×1 inclinado (plano x = z) com furo quadrado 0,5×0,5; holeSameWay: furo no mesmo sentido do contorno externo (como o AS às vezes entrega).
static (double[][] P, int[][] face) SquareWithHole(bool holeSameWay)
{
    var P = new[]
    {
        new double[] { 0, 0, 0 }, new double[] { 1, 0, 1 }, new double[] { 1, 1, 1 }, new double[] { 0, 1, 0 },
        new double[] { 0.25, 0.25, 0.25 }, new double[] { 0.75, 0.25, 0.75 }, new double[] { 0.75, 0.75, 0.75 }, new double[] { 0.25, 0.75, 0.25 },
    };
    int[] hole = holeSameWay ? new[] { 4, 5, 6, 7 } : new[] { 7, 6, 5, 4 };
    return (P, new[] { new[] { 0, 1, 2, 3 }, hole });
}
foreach (bool same in new[] { false, true })
    Run($"face com furo triangulada (furo {(same ? "no mesmo sentido" : "oposto")}): área = externa − furo, sentido preservado", () =>
    {
        var (P, face) = SquareWithHole(same);
        List<int[]>? tris = BodyGeometry.TriangulateWithHoles(face, i => P[i]);
        True(tris is { Count: >= 8 }, "triângulos");
        double area = tris!.Sum(t => TriArea(P, t[0], t[1], t[2]));
        double expected = Math.Sqrt(2) * (1 - 0.25);
        True(Math.Abs(area - expected) < 1e-9, $"área {area} ≠ {expected}");
        // Normal de cada triângulo no mesmo sentido do contorno externo (0,1,2,3 → normal (-1,0,1)/√2).
        foreach (int[] t in tris!)
        {
            double[] a = P[t[0]], b = P[t[1]], c = P[t[2]];
            double nx = (b[1] - a[1]) * (c[2] - a[2]) - (b[2] - a[2]) * (c[1] - a[1]), nz = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
            True(-nx + nz > 0, "sentido do triângulo igual ao do contorno externo");
        }
        True(tris.All(t => !t.Contains(-1)), "índices válidos");
    });
Run("chapa com furo no IFC: só faces simples (sem IfcIndexedPolygonalFaceWithVoids)", () =>
    True(!ifcB.Contains("=IFCINDEXEDPOLYGONALFACEWITHVOIDS(") && ifcB.Contains("=IFCINDEXEDPOLYGONALFACE(("), "faces simples"));
Run("sólido com faces para dentro é invertido (volume positivo)", () =>
{
    // Cubo unitário com todas as faces viradas para dentro.
    double[][] P = { new double[] { 0, 0, 0 }, new double[] { 1, 0, 0 }, new double[] { 1, 1, 0 }, new double[] { 0, 1, 0 }, new double[] { 0, 0, 1 }, new double[] { 1, 0, 1 }, new double[] { 1, 1, 1 }, new double[] { 0, 1, 1 } };
    int[][][] inward = { new[] { new[] { 0, 1, 2, 3 } }, new[] { new[] { 4, 7, 6, 5 } }, new[] { new[] { 0, 4, 5, 1 } }, new[] { new[] { 1, 5, 6, 2 } }, new[] { new[] { 2, 6, 7, 3 } }, new[] { new[] { 3, 7, 4, 0 } } };
    List<int[][]> fixedFaces = BodyGeometry.Prepare(inward, i => P[i]);
    True(fixedFaces[0][0].SequenceEqual(new[] { 3, 2, 1, 0 }), "base virada para baixo (para fora)");
    List<int[][]> again = BodyGeometry.Prepare(fixedFaces, i => P[i]);
    True(again[0][0].SequenceEqual(new[] { 3, 2, 1, 0 }), "já para fora: não inverte de novo");
});

Run("classe IFC do usuário: chapa marcada como laje sai IfcSlab FLOOR com ObjectType", () =>
{
    string plateLaje = Plate.Replace("\"handle\":\"C7\",", "\"handle\":\"C7\",\"ifcOverride\":{\"class\":\"IfcSlab\",\"predefinedType\":\"FLOOR\",\"objectType\":\"Laje 1\"},");
    Extraction xo = DiagnosticImporter.Import(Run1, new[] { plateLaje, Bolt, Joint, Internal });
    True(xo.Elements[0].IfcOverride == new IfcOverride("IfcSlab", "FLOOR", "Laje 1"), "lido do JSON");
    string s = IfcExporter.Export(xo, new ExportOptions(Geo: geo), out ExportReport ro);
    True(Regex.IsMatch(s, @"=IFCSLAB\('[^']{22}',\$,'[^']*',\$,'Laje 1',#\d+,#\d+,'C7',\.FLOOR\.\);"), "linha IfcSlab com corpo, tag e tipo");
    True(!s.Contains("=IFCPLATE("), "não sai mais como IfcPlate");
    True(ro.ExportedByIfcClass["IfcSlab"] == 1 && ro.ClassOverrides == 1, "relatório");
    True(s.Contains("'IfcClassOverride'"), "rastro no AS_Origin");
    True(s.Contains("=IFCGROUP("), "ligação continua grupo");
});
Run("classe IFC do usuário: inválida ou de dado antigo é ignorada", () =>
{
    True(IfcOverride.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"class":"IfcSlab","predefinedType":"JOIST"}""")) is null, "tipo de outra classe");
    True(IfcOverride.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"class":"IfcWindow","predefinedType":"WINDOW"}""")) is null, "classe fora do catálogo");
    True(new IfcOverride("IfcBeam", "USERDEFINED").Validate() is not null, "USERDEFINED exige ObjectType");
    True(IfcOverride.FromBytes(System.Text.Encoding.UTF8.GetBytes("lixo")) is null, "bytes inválidos");
    var ok = new IfcOverride("IfcMember", "PURLIN", "Terça cobertura");
    True(IfcOverride.FromBytes(ok.ToBytes()) == ok, "ida e volta em bytes (UTF-8)");
});

Run("classe IFC padrão (janela Classe IFC) = classe que o exportador grava sem escolha", () =>
{
    Extraction xd = DiagnosticImporter.Import(Run1, new[] { Plate, Bolt, Joint, Internal });
    NeutralElement plate = xd.Elements[0];
    True(IfcOverride.DefaultFor(plate.Category) == new IfcOverride("IfcPlate", "SHEET"), "chapa: " + plate.Category);
    string s = IfcExporter.Export(xd, new ExportOptions(Geo: geo), out _);
    True(Regex.IsMatch(s, @"=IFCPLATE\('[^']{22}',\$,'[^']*',\$,'[^']*',#\d+,#\d+,'C7',\.SHEET\.\);"), "IfcPlate SHEET no IFC");
    True(IfcOverride.DefaultFor("beam") == new IfcOverride("IfcBeam", "BEAM"), "perfil");
    True(IfcOverride.DefaultFor("special_part") == new IfcOverride("IfcBuildingElementProxy", "NOTDEFINED"), "peça especial");
    True(IfcOverride.DefaultFor("weld") is null && IfcOverride.DefaultFor("joint") is null && IfcOverride.DefaultFor("bolts") is null, "não trocáveis");
    True(IfcExporter.Overridable("special_part") && !IfcExporter.Overridable("weld"), "mesma regra do exportador");
});

Run("cor da layer: peça pintada com IfcSurfaceStyle da cor da sua layer", () =>
{
    // run.json com as cores das layers; chapa na layer "Chapas" (laranja), parafuso numa layer sem cor registrada.
    string runC = Run1.TrimEnd('}') + ""","layerColors":{"Chapas":[255,128,0],"0":[255,255,255]}}""";
    string plateC = Plate.Replace("\"handle\":\"C7\",", "\"handle\":\"C7\",\"layer\":\"chapas\",");
    string boltC = Bolt.Replace("\"handle\":\"C9\",", "\"handle\":\"C9\",\"layer\":\"SemCor\",");
    Extraction xc = DiagnosticImporter.Import(runC, new[] { plateC, boltC });
    NeutralElement pe = xc.Elements.Single(e => e.SourceHandle == "C7"), be = xc.Elements.Single(e => e.SourceHandle == "C9");
    True(pe.Layer == "chapas" && pe.LayerColor is [255, 128, 0], "cor achada pelo nome da layer (sem diferença de maiúsculas)");
    True(be.Layer == "SemCor" && be.LayerColor is null, "layer sem cor registrada fica sem cor");
    string s = IfcExporter.Export(xc, new ExportOptions(), out ExportReport rc);
    True(Regex.IsMatch(s, @"=IFCCOLOURRGB\('chapas',1\.,0\.50196\d*,0\.\);"), "IfcColourRgb laranja");
    True(Regex.Matches(s, "=IFCSURFACESTYLE\\(").Count == 1 && s.Contains("=IFCSURFACESTYLESHADING("), "um estilo por cor");
    True(Regex.Matches(s, "=IFCSTYLEDITEM\\(").Count == 1, "só a chapa pintada");
    True(rc.Limitations.Any(l => l.StartsWith("Cores:")), "relatório cita as cores");

    string none = IfcExporter.Export(DiagnosticImporter.Import(Run1, new[] { Plate }), new ExportOptions(), out _);
    True(!none.Contains("IFCSTYLEDITEM"), "sem layerColors: sem cor (exportação antiga continua igual)");
});

Console.WriteLine($"{passed} passaram, {failed} falharam");
return failed == 0 ? 0 : 1;
