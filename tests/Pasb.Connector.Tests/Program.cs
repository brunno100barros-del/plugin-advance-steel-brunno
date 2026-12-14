using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Pasb.Bridge;
using Pasb.Connector;
using Pasb.IfcExport;
using Pasb.Mcp;
using Pasb.Model;
using Pasb.Ui;

namespace Pasb.Connector.Tests;

/// <summary>
/// Testes do Conector IA sem Advance Steel: ponte local, servidor MCP e lógica das ferramentas.
/// O "Advance Steel" aqui é um manipulador falso que responde com um modelo sintético.
/// </summary>
internal static class Program
{
    private static int _failed, _passed;
    private static readonly string Temp = Path.Combine(Path.GetTempPath(), "pasb-conn-tests-" + Guid.NewGuid().ToString("N"));

    private const string Run_ = """{"insunits":"Millimeters"}""";
    private const string Plate = """{"handle":"2F1","clrType":"Autodesk.AdvanceSteel.Modelling.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[{"technicalName":"Thickness","declaringType":"PlateBase","source":"property","dataType":"Double","status":"Read","rawValue":12.5}]}""";
    private const string Weld = """{"handle":"D5","clrType":"Autodesk.AdvanceSteel.Modelling.WeldLine","inheritance":["WeldLine","WeldPattern","AtomicElement","FilerObject"],"properties":[]}""";

    private static Extraction Model() => DiagnosticImporter.Import(Run_, new[] { Plate, Weld });

    [STAThread]
    private static int Main()
    {
        // Criar janelas (teste da numeração) instalaria um contexto que exige laço de mensagens; sem ele os testes
        // assíncronos seguintes ficariam esperando para sempre.
        System.Windows.Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
        Directory.CreateDirectory(Temp);
        try
        {
            RunAll().GetAwaiter().GetResult();
        }
        finally
        {
            try { Directory.Delete(Temp, recursive: true); } catch (Exception) { }
        }
        Console.WriteLine($"{_passed} passaram, {_failed} falharam");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task RunAll()
    {
        // ------------------------------------------------------------------ lógica das ferramentas
        Run("handle: aceita 2f1 e 0x2F1; recusa texto", () =>
        {
            True(ConnectorLogic.NormalizeHandle("2f1") == "2F1" && ConnectorLogic.NormalizeHandle(" 0x2F1 ") == "2F1", "normaliza");
            Throws(() => ConnectorLogic.NormalizeHandle("abc;drop"), "inválido");
            Throws(() => ConnectorLogic.NormalizeHandle(""), "vazio");
        });
        Run("resumo do modelo: contagens, filtro e limite", () =>
        {
            JsonObject r = ConnectorLogic.Summarize(Model(), "C:\\diag", true, 1, null);
            True(r["totalObjects"]!.GetValue<int>() == 2 && r["countsByCategory"]!["plate"]!.GetValue<int>() == 1, "contagens");
            True(r["listedObjects"]!.GetValue<int>() == 1 && r["truncated"]!.GetValue<bool>(), "limite");
            JsonObject f = ConnectorLogic.Summarize(Model(), "C:\\diag", true, 10, "weld");
            True(f["matchingObjects"]!.GetValue<int>() == 1 && f["objects"]![0]!["handle"]!.GetValue<string>() == "D5", "filtro por categoria");
            True(r["objects"]![0]!["Thickness"]!.GetValue<double>() == 12.5, "descritor curto");
        });
        Run("objeto: todas as propriedades; handle inexistente vira erro", () =>
        {
            JsonObject o = ConnectorLogic.DescribeObject(Model(), "2f1", true);
            True(o["category"]!.GetValue<string>() == "plate" && o["propertyCount"]!.GetValue<int>() == 1, "propriedades");
            True(o["properties"]![0]!["key"]!.GetValue<string>() == "PlateBase.Thickness", "chave");
            Throws(() => ConnectorLogic.DescribeObject(Model(), "FFF", true), "inexistente");
        });
        Run("exportação: parâmetros sobre a configuração da janela, sem alterá-la", () =>
        {
            var baseline = new ExportSettings { ProjectName = "Janela", Geo = GeoChoice.None };
            var p = JsonNode.Parse("""
                {"output_path":"__OUT__","georeference":"local","local_crs_name":"Obra","target_point":[12500,3000,800],
                 "target_unit":"mm","angle_mode":"azimuth","angle_degrees":30,"object_groups":["plates"]}
                """.Replace("__OUT__", Path.Combine(Temp, "a.ifc").Replace("\\", "\\\\")))!.AsObject();
            ExportSettings s = ConnectorLogic.ApplyExportParameters(baseline, p, 0.001, out bool ow);
            True(!ow && s.Geo == GeoChoice.Local && s.TargetUnit == TargetUnit.Millimeters && s.AngleMode == AngleInput.Azimuth, "campos");
            True(s.ProjectName == "Janela" && baseline.Geo == GeoChoice.None, "herda da janela e não altera a janela");
            True(s.Groups[ObjectGroups.Plates] && !s.Groups[ObjectGroups.Welds], "grupos");
            True(Math.Abs(s.ToGeoParameters(0.001)!.TargetPoint.X - 12.5) < 1e-12, "mm → m");
        });
        Run("exportação: erros claros (desconhecido, relativo, enum, tipo)", () =>
        {
            var b = new ExportSettings();
            string Err(string json)
            {
                try { ConnectorLogic.ApplyExportParameters(b, JsonNode.Parse(json)!.AsObject(), 0.001, out _); return ""; }
                catch (BridgeException ex) { return ex.Message; }
            }
            True(Err("""{"output_path":"C:\\x\\a.ifc","apagar_tudo":true}""").Contains("desconhecido"), "parâmetro desconhecido");
            True(Err("""{"output_path":"a.ifc"}""").Contains("caminho completo"), "caminho relativo");
            True(Err("""{"output_path":"C:\\x\\a.ifc","georeference":"wgs"}""").Contains("georeference"), "enum");
            True(Err("""{"output_path":"C:\\x\\a.ifc","utm_zone":"vinte"}""").Contains("tipo errado"), "tipo");
            True(Err("""{}""").Contains("arquivo de saída"), "saída obrigatória");
        });
        Run("exportação: grava IFC e relatório; recusa sobrescrever sem overwrite", () =>
        {
            string outPath = Path.Combine(Temp, "b.ifc");
            var p = new JsonObject { ["output_path"] = outPath };
            ExportSettings s = ConnectorLogic.ApplyExportParameters(new ExportSettings(), p, 0.001, out _);
            JsonObject r = ConnectorLogic.Export(Model(), s, 0.001, "C:\\diag");
            True(File.Exists(outPath) && File.ReadAllText(outPath).Contains("=IFCPLATE("), "IFC");
            True(File.Exists(Path.ChangeExtension(outPath, ".report.json")), "relatório");
            True(r["exportedByIfcClass"]!["IfcPlate"]!.GetValue<int>() == 1, "resumo");
            Throws(() => ConnectorLogic.ApplyExportParameters(new ExportSettings(), new JsonObject { ["output_path"] = outPath }, 0.001, out _), "já existe");
            ConnectorLogic.ApplyExportParameters(new ExportSettings(), new JsonObject { ["output_path"] = outPath, ["overwrite"] = true }, 0.001, out bool ow);
            True(ow, "overwrite");
        });

        Run("registro no Claude Code: só a entrada pasb, com cópia de segurança", () =>
        {
            string cfg = Path.Combine(Temp, "claude.json");
            File.WriteAllText(cfg, """{"outraChave":{"x":1},"mcpServers":{"outro":{"command":"a.exe"}}}""");
            Registration.Register(cfg, @"C:\PASB\Pasb.Mcp.exe");
            JsonObject r = JsonNode.Parse(File.ReadAllText(cfg))!.AsObject();
            True(r["outraChave"]!["x"]!.GetValue<int>() == 1 && r["mcpServers"]!["outro"]!["command"]!.GetValue<string>() == "a.exe", "preserva o resto");
            True(r["mcpServers"]!["pasb"]!["command"]!.GetValue<string>() == @"C:\PASB\Pasb.Mcp.exe", "entrada pasb");
            True(Directory.GetFiles(Temp, "claude.json.pasb-backup-*").Length == 1, "cópia de segurança");
            Registration.Unregister(cfg);
            JsonObject u = JsonNode.Parse(File.ReadAllText(cfg))!.AsObject();
            True(u["mcpServers"]!["pasb"] == null && u["mcpServers"]!["outro"] != null, "remove só pasb");
            string bad = Path.Combine(Temp, "bad.json");
            File.WriteAllText(bad, "{ quebrado");
            bool refused = false;
            try { Registration.Register(bad, "x.exe"); } catch (InvalidDataException) { refused = true; }
            True(refused && File.ReadAllText(bad) == "{ quebrado", "JSON inválido: não altera");
        });

        Run("lista de material: agrupa barras, ignora compostas, chapas e parafusos", () =>
        {
            static string Beam(string h, string cls, double len, double grams, double paintMm2) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A." + cls + "\",\"inheritance\":[\"" + cls + "\",\"Beam\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" +
                "{\"technicalName\":\"ProfSectionName\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":\"U100\"}," +
                "{\"technicalName\":\"Material\",\"declaringType\":\"AtomicElement\",\"status\":\"Read\",\"rawValue\":\"S235JRG2\"}," +
                "{\"technicalName\":\"GetLength\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":" + len.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetWeight\",\"declaringType\":\"Beam\",\"argument\":\"1\",\"status\":\"Read\",\"rawValue\":" + grams.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetPaintArea\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":" + paintMm2.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}]}";
            const string plate = """{"handle":"P1","clrType":"A.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[{"technicalName":"Thickness","declaringType":"PlateBase","status":"Read","rawValue":12.5},{"technicalName":"Length","declaringType":"PlateBase","status":"Read","rawValue":200},{"technicalName":"Width","declaringType":"PlateBase","status":"Read","rawValue":300},{"technicalName":"GetWeight","declaringType":"PlateBase","status":"Read","rawValue":5887.5},{"technicalName":"Material","declaringType":"AtomicElement","status":"Read","rawValue":"S275"}]}""";
            const string bolts = """{"handle":"B1","clrType":"A.FinitRectScrewBoltPattern","inheritance":["FinitRectScrewBoltPattern","ScrewBoltPattern","BoltPattern","AtomicElement","FilerObject"],"properties":[{"technicalName":"ScrewDiameter","declaringType":"ScrewBoltPattern","status":"Read","rawValue":16},{"technicalName":"ScrewLength","declaringType":"ScrewBoltPattern","status":"Read","rawValue":50},{"technicalName":"GetMidpoints","declaringType":"BoltPattern","status":"Read","rawValue":[[0,0,0],[1,0,0],[2,0,0],[3,0,0]]}]}""";
            Extraction x = DiagnosticImporter.Import(Run_, new[]
            {
                Beam("51C", "StraightBeam", 1084.4985857864378, 11495.685, 403400), Beam("524", "StraightBeam", 1084.4985857864378, 11495.685, 403400),
                Beam("528", "StraightBeam", 1669, 17691.4, 620900), Beam("4CC", "CompoundStraightBeam", 1084.5, 21730, 762600), plate, bolts,
            });
            MaterialListResult m = MaterialList.Build(x);
            True(m.Rows.Count == 4, "4 linhas: " + m.Rows.Count);
            True(m.Rows[0].Kind == "Perfil" && m.Rows[0].LengthMm == 1669 && m.Rows[1].Quantity == 2 && m.Rows[1].LengthMm == 1084.5, "perfis agrupados, maior primeiro");
            True(Math.Abs(m.Rows[1].TotalKg!.Value - 22.99) < 0.01 && Math.Abs(m.Rows[1].TotalPaintM2!.Value - 0.8068) < 1e-4, "peso e pintura do grupo");
            True(m.Rows[2].Description == "Chapa #12,50 300x200" && Math.Abs(m.Rows[2].UnitKg!.Value - 5.8875) < 1e-9, "chapa: " + m.Rows[2].Description);
            True(m.Rows[3].Description == "M16x50" && m.Rows[3].Quantity == 4, "parafusos: " + m.Rows[3].Description);
            True(m.ExcludedCompounds.SequenceEqual(new[] { "4CC" }) && m.Notes[0].Contains("composta"), "composta fora da soma");
            True(Math.Abs(m.TotalKg - (11.495685 * 2 + 17.6914 + 5.8875)) < 1e-6 && m.TotalBeamLengthMm == 1084.5 * 2 + 1669, "totais");
            JsonObject j = MaterialList.ToJson(m);
            True(j["rows"]!.AsArray().Count == 4 && j["excludedCompoundBeams"]![0]!.GetValue<string>() == "4CC", "json");
        });

        Run("tabelas: resumo de perfis, parafusos, chumbadores e chapas por espessura", () =>
        {
            static string Bar(string h, string sec, double len, double kgm, double paintMm2) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A.StraightBeam\",\"inheritance\":[\"StraightBeam\",\"Beam\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" +
                "{\"technicalName\":\"ProfSectionName\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":\"" + sec + "\"}," +
                "{\"technicalName\":\"Material\",\"declaringType\":\"AtomicElement\",\"status\":\"Read\",\"rawValue\":\"S235JRG2\"}," +
                "{\"technicalName\":\"GetLength\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":" + len.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetWeightPerMeter\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":" + kgm.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetWeight\",\"declaringType\":\"Beam\",\"argument\":\"1\",\"status\":\"Read\",\"rawValue\":" + (len * kgm).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetPaintArea\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":" + paintMm2.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}]}";
            static string Plate(string h, double t, double areaMm2, double grams, double paintMm2) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A.Plate\",\"inheritance\":[\"Plate\",\"PlateBase\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" +
                "{\"technicalName\":\"Thickness\",\"declaringType\":\"PlateBase\",\"status\":\"Read\",\"rawValue\":" + t.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"Material\",\"declaringType\":\"AtomicElement\",\"status\":\"Read\",\"rawValue\":\"S235JRG2\"}," +
                "{\"technicalName\":\"GetArea\",\"declaringType\":\"PlateBase\",\"status\":\"Read\",\"rawValue\":" + areaMm2.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetWeight\",\"declaringType\":\"PlateBase\",\"status\":\"Read\",\"rawValue\":" + grams.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"GetPaintArea\",\"declaringType\":\"PlateBase\",\"status\":\"Read\",\"rawValue\":" + paintMm2.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}]}";
            static string Bolts(string h, string cls, string inh, double d, double l, int n, double grams) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A." + cls + "\",\"inheritance\":[\"" + cls + "\"," + inh + "\"BoltPattern\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" +
                "{\"technicalName\":\"ScrewDiameter\",\"declaringType\":\"ScrewBoltPattern\",\"status\":\"Read\",\"rawValue\":" + d.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"ScrewLength\",\"declaringType\":\"ScrewBoltPattern\",\"status\":\"Read\",\"rawValue\":" + l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}," +
                "{\"technicalName\":\"Grade\",\"declaringType\":\"ScrewBoltPattern\",\"status\":\"Read\",\"rawValue\":\"10.9\"}," +
                "{\"technicalName\":\"Standard\",\"declaringType\":\"ScrewBoltPattern\",\"status\":\"Read\",\"rawValue\":\"14399-4\"}," +
                "{\"technicalName\":\"NumberOfScrews\",\"declaringType\":\"BoltPattern\",\"status\":\"Read\",\"rawValue\":" + n + "}," +
                "{\"technicalName\":\"GetWeight\",\"declaringType\":\"" + (cls == "AnchorPattern" ? "AnchorPattern" : "ScrewBoltPattern") + "\",\"status\":\"Read\",\"rawValue\":" + grams.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}]}";
            Extraction x = DiagnosticImporter.Import(Run_, new[]
            {
                Bar("1", "U100", 1084.5, 10.6, 403500), Bar("2", "U100", 965.5, 10.6, 359200), Bar("3", "U100", 1669, 10.6, 620900), Bar("4", "HEA200", 3000, 42.3, 3420000),
                Plate("P1", 4.75, 19600, 730.835, 42012), Plate("P2", 4.75, 19600, 730.835, 42012), Plate("P3", 12.5, 40000, 3925, 85000),
                Bolts("B1", "FinitRectScrewBoltPattern", "\"ScrewBoltPattern\",", 12, 35, 4, 149.44), Bolts("B2", "FinitRectScrewBoltPattern", "\"ScrewBoltPattern\",", 12, 35, 2, 74.72),
                Bolts("B3", "FinitRectScrewBoltPattern", "\"ScrewBoltPattern\",", 16, 50, 6, 600), Bolts("A1", "AnchorPattern", "\"ScrewBoltPattern\",", 20, 400, 4, 4000),
            });
            MaterialTable s = MaterialTables.Build(x, MaterialTableKind.ProfileSummary, "T.dwg");
            True(s.Rows.Count == 2 && s.Rows[1][1] == "U100" && s.Rows[1][3] == "3", "U100 num único item com 3 barras");
            True(s.Rows[1][4] == "3,719" && s.Rows[1][5] == "10,60" && s.Rows[1][6] == "39,42", "comprimento total, kg/m e kg: " + string.Join("|", s.Rows[1]));
            True(s.Rows[1][7] == "1,384" && s.Total![3] == "4" && s.Total[6] == "166,32", "pintura e total: " + string.Join("|", s.Total!));
            MaterialTable b = MaterialTables.Build(x, MaterialTableKind.Bolts, "T.dwg");
            True(b.Rows.Count == 2 && b.Rows[0][1] == "M12 x 35" && b.Rows[0][4] == "6" && b.Rows[0][2] == "10.9" && b.Rows[0][3] == "14399-4", "parafusos M12: " + string.Join("|", b.Rows[0]));
            True(b.Total![4] == "12" && b.Rows.All(r => !r[1].Contains("400")), "total de parafusos sem chumbadores");
            MaterialTable a = MaterialTables.Build(x, MaterialTableKind.Anchors, "T.dwg");
            True(a.Rows.Count == 1 && a.Rows[0][4] == "4" && a.Rows[0][5] == "4,000", "chumbadores: " + string.Join("|", a.Rows[0]));
            MaterialTable p = MaterialTables.Build(x, MaterialTableKind.Plates, "T.dwg");
            True(p.Rows.Count == 2 && p.Rows[0][1] == "4,75" && p.Rows[0][3] == "2" && p.Rows[0][4] == "0,039" && p.Rows[0][5] == "1,46", "chapas #4,75: " + string.Join("|", p.Rows[0]));
            True(p.Rows[1][1] == "12,50" && p.Total![3] == "3", "chapas #12,50 e total");
            True(MaterialTables.Build(DiagnosticImporter.Import(Run_, new[] { Bar("9", "U100", 1000, 10.6, 1) }), MaterialTableKind.Anchors, "T").IsEmpty, "sem chumbadores = tabela vazia");
            True(MaterialTables.TryParseKind("profile_summary", out var k) && k == MaterialTableKind.ProfileSummary && !MaterialTables.TryParseKind("xyz", out _), "nomes do conector");
            JsonObject j = MaterialTables.ToJson(s);
            True(j["columns"]!.AsArray().Count == 8 && j["rows"]!.AsArray().Count == 2, "json da tabela");
        });

        Run("numeração itemizada: itens por espessura, perfil e diâmetro x comprimento", () =>
        {
            static string P(string tn, string dt, string v, string? arg = null) =>
                "{\"technicalName\":\"" + tn + "\",\"declaringType\":\"" + dt + "\"" + (arg != null ? ",\"argument\":\"" + arg + "\"" : "") + ",\"status\":\"Read\",\"rawValue\":" + v + "}";
            static string E(string h, string cls, string inh, params string[] props) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A." + cls + "\",\"inheritance\":[\"" + cls + "\"," + inh + "\"AtomicElement\",\"FilerObject\"],\"properties\":[" + string.Join(",", props) + "]}";
            string beam(string h, string sec, string mat = "S235", string note = "\"\"", string cls = "StraightBeam") =>
                E(h, cls, "\"Beam\",", P("ProfSectionName", "Beam", "\"" + sec + "\""), P("Material", "AtomicElement", "\"" + mat + "\""), P("Note", "AtomicElement", note), P("GetUserAttribute", "AtomicElement", "\"" + (h == "B3" ? "SAIR" : "") + "\"", "0"));
            string plate(string h, double t, string cls = "Plate") => E(h, cls, "\"PlateBase\",", P("Thickness", "PlateBase", t.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("Material", "AtomicElement", "\"S275\""));
            string bolt(string h, double d, double l, string cls = "FinitRectScrewBoltPattern", string inh = "\"ScrewBoltPattern\",\"BoltPattern\",") =>
                E(h, cls, inh, P("ScrewDiameter", "ScrewBoltPattern", d.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("ScrewLength", "ScrewBoltPattern", l.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("Grade", "ScrewBoltPattern", "\"10.9\""));
            string compound = E("C1", "CompoundStraightBeam", "\"CompoundBeam\",\"Beam\",", P("ProfSectionName", "Beam", "\"Default\""), P("CompoundClassName", "CompoundBeam", "\"Compound2U\""));
            Extraction x = DiagnosticImporter.Import(Run_, new[]
            {
                beam("B1", "U100"), beam("B2", "U100"), beam("B3", "U100"), beam("B4", "W200x15"), beam("B5", "U100", cls: "BentBeam"), compound,
                plate("P1", 4.75), plate("P2", 4.75), plate("P3", 12.5), plate("P4", 4.75, "FoldedPlate"),
                bolt("S1", 12, 35), bolt("S2", 12, 35), bolt("S3", 16, 50), bolt("A1", 20, 400, "AnchorPattern", "\"ScrewBoltPattern\",\"BoltPattern\","),
                E("W1", "WeldLine", "\"WeldPattern\","),
            });
            var o = new ItemOptions();
            ItemResult r = ItemNumbering.Compute(x, o);
            string Show(ItemResult rr) => string.Join(" | ", rr.Rows.Select(w => $"{w.Mark}:{ItemNumbering.CategoryName(w.Category)} {w.Type} x{w.Quantity}"));
            // Ordem padrão: chapas, vigas, parafusos; chumbador desmarcado por padrão; solda ignorada.
            True(Show(r) == "1:Chapa 4.75 x3 | 2:Chapa 12.5 x1 | 3:Viga 2U (composto) x1 | 4:Viga U100 x4 | 5:Viga W200x15 x1 | 6:Parafuso Ø12 x 35 10.9 x2 | 7:Parafuso Ø16 x 50 10.9 x1", Show(r));
            True(r.Excluded.Single().Handle == "A1" && r.Excluded.Single().Reason == "categoria desmarcada", "chumbador fora");
            True(r.Assignments("")["P4"].mark == "1" && r.Assignments("")["B5"].mark == "4", "dobrada/curva agrupadas com as retas");

            o.GroupBent = false; o.Prefix = "M-"; o.Start = 10; o.Enabled.Add(ItemCategory.Anchor);
            o.Order = new() { ItemCategory.Beam, ItemCategory.Plate, ItemCategory.Bolt, ItemCategory.Anchor };
            ItemResult r2 = ItemNumbering.Compute(x, o);
            True(r2.Rows[0].Mark == "M-10" && r2.Rows[0].Category == ItemCategory.Beam, "prefixo, início e ordem das categorias");
            True(r2.Rows.Any(w => w.Type == "U100 (curva)" && w.Quantity == 1) && r2.Rows.Any(w => w.Type == "4.75 (dobrada)"), "separa curvas e dobradas");
            True(r2.Rows.Last().Category == ItemCategory.Anchor && r2.Rows.Last().Type == "Ø20 x 400 10.9", "chumbador por último");
            var asg = r2.Assignments("M-");
            True(asg["B1"] == ("M-11", "M-", "11") || asg["B1"].prefix == "M-", "atribuição com prefixo e número separados");

            o.SortBy = ItemSortBy.Quantity; o.Descending = true; o.GroupBent = true;
            ItemResult r3 = ItemNumbering.Compute(x, o);
            True(r3.Rows[0].Type == "U100" && r3.Rows[0].Quantity == 4, "vigas por quantidade, decrescente");

            o.Filters.Add(new ItemFilter(FilterField.UserAttribute1, FilterOp.NotContains, "sair"));
            o.Filters.Add(new ItemFilter(FilterField.Type, FilterOp.NotEquals, "w200x15"));
            ItemResult r4 = ItemNumbering.Compute(x, o);
            True(r4.Excluded.Any(e => e.Handle == "B3" && e.Reason.StartsWith("filtro: Atributo do usuário 1 não contém")), "filtro por atributo");
            True(r4.Excluded.Any(e => e.Handle == "B4") && !r4.Rows.Any(w => w.Type == "W200x15"), "filtro por tipo (sem diferenciar maiúsculas)");
            True(r4.Rows.First(w => w.Type == "U100").Quantity == 3, "B3 fora, campo dele não seria alterado");
            True(NaturalComparer.Instance.Compare("4.75", "12.5") < 0 && NaturalComparer.Instance.Compare("U100", "U80") > 0 && NaturalComparer.Instance.Compare("L50x5", "L100x10") < 0, "ordem natural");
        });

        Run("janela de numeração: prévia, prefixo, ordem e opções lembradas", () =>
        {
            const string beam = """{"handle":"B1","clrType":"A.StraightBeam","inheritance":["StraightBeam","Beam","AtomicElement","FilerObject"],"properties":[{"technicalName":"ProfSectionName","declaringType":"Beam","status":"Read","rawValue":"U100"}]}""";
            const string plate = """{"handle":"P1","clrType":"A.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[{"technicalName":"Thickness","declaringType":"PlateBase","status":"Read","rawValue":6.3}]}""";
            Extraction x = DiagnosticImporter.Import(Run_, new[] { beam, plate });
            var o = new ItemOptions();
            using var dlg = new NumberingDialog(x, o);
            True(dlg.Result.Rows.Count == 2 && dlg.Result.Rows[0].Category == ItemCategory.Plate && dlg.Result.Rows[0].Type == "6.3", "prévia inicial: chapa primeiro");
            var prefix = (System.Windows.Forms.TextBox)typeof(NumberingDialog).GetField("_prefix", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(dlg)!;
            prefix.Text = "IT-";
            True(dlg.Result.Rows[0].Mark == "IT-1" && dlg.Result.Rows[1].Mark == "IT-2", "prefixo atualiza a prévia: " + string.Join(",", dlg.Result.Rows.Select(r => r.Mark)));
            var cats = (System.Windows.Forms.DataGridView)typeof(NumberingDialog).GetField("_cats", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(dlg)!;
            typeof(NumberingDialog).GetMethod("MoveCategory", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(dlg, new object[] { 1, -1 });
            True(o.Order[0] == ItemCategory.Beam && dlg.Result.Rows[0].Type == "U100", "↑ coloca vigas antes das chapas");
            cats.Rows[0].Cells[0].Value = false; dlg.Collect();
            True(dlg.Result.Rows.Single().Category == ItemCategory.Plate && dlg.Result.Excluded.Single().Reason == "categoria desmarcada", "categoria desmarcada sai da numeração");
            string path = Path.Combine(Temp, "numbering.json");
            o.Filters.Add(new ItemFilter(FilterField.Material, FilterOp.IsEmpty, ""));
            NumberingSettings.Save(o, path);
            ItemOptions r = NumberingSettings.Load(path);
            True(r.Prefix == "IT-" && r.Order[0] == ItemCategory.Beam && !r.Enabled.Contains(ItemCategory.Beam) && r.Filters.Single().Op == FilterOp.IsEmpty, "opções lembradas");
        });

        Run("numeração seletiva: itens desmarcados não são numerados nem gastam número", () =>
        {
            const string beam = """{"handle":"B1","clrType":"A.StraightBeam","inheritance":["StraightBeam","Beam","AtomicElement","FilerObject"],"properties":[{"technicalName":"ProfSectionName","declaringType":"Beam","status":"Read","rawValue":"U100"}]}""";
            const string plate = """{"handle":"P1","clrType":"A.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[{"technicalName":"Thickness","declaringType":"PlateBase","status":"Read","rawValue":6.3}]}""";
            Extraction x = DiagnosticImporter.Import(Run_, new[] { beam, plate });
            var o = new ItemOptions();
            o.Skipped.Add(ItemNumbering.ItemKey(ItemCategory.Plate, "6.3"));
            ItemResult r = ItemNumbering.Compute(x, o);
            True(r.Rows.Single().Type == "U100" && r.Rows.Single().Mark == "1", "só a viga é numerada e começa em 1");
            True(r.Candidates.Count == 2 && !r.Candidates.Single(c => c.Category == ItemCategory.Plate).Selected, "a chapa continua na lista, desmarcada");
            True(r.Excluded.Single().Handle == "P1" && r.Excluded.Single().Reason == "item desmarcado", "motivo: item desmarcado");
            True(!r.Assignments("").ContainsKey("P1"), "peça desmarcada não recebe marca");

            var o2 = new ItemOptions();
            using var dlg = new NumberingDialog(x, o2);
            var grid = (System.Windows.Forms.DataGridView)typeof(NumberingDialog).GetField("_preview", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(dlg)!;
            True(grid.Rows.Count == 2 && grid.Rows[0].Cells[0].Value is true, "prévia traz a caixa Numerar marcada");
            grid.Rows[0].Cells[0].Value = false;   // chapa
            True(dlg.Result.Rows.Single().Category == ItemCategory.Beam && dlg.Result.Rows.Single().Mark == "1", "desmarcar na prévia tira a chapa");
            True(grid.Rows.Count == 2 && grid.Rows[0].Cells[0].Value is false, "a linha desmarcada fica visível para marcar de novo");
            grid.Rows[0].Cells[0].Value = true;
            True(dlg.Result.Rows.Count == 2, "marcar de novo volta a numerar");
        });

        Run("numeração: selecionar peças na tela é opcional e soma com filtros e itens", () =>
        {
            static string B(string h, string sec) => "{\"handle\":\"" + h + "\",\"clrType\":\"A.StraightBeam\",\"inheritance\":[\"StraightBeam\",\"Beam\",\"AtomicElement\",\"FilerObject\"],\"properties\":[{\"technicalName\":\"ProfSectionName\",\"declaringType\":\"Beam\",\"status\":\"Read\",\"rawValue\":\"" + sec + "\"}]}";
            const string plate = """{"handle":"P1","clrType":"A.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[{"technicalName":"Thickness","declaringType":"PlateBase","status":"Read","rawValue":6.3}]}""";
            Extraction x = DiagnosticImporter.Import(Run_, new[] { B("1A", "U100"), B("1B", "U100"), B("1C", "W200x15"), plate });
            True(ItemNumbering.Compute(x, new ItemOptions()).Parts == 4, "sem seleção: modelo todo");
            var o = new ItemOptions { OnlyHandles = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1a", "1c" } };
            ItemResult r = ItemNumbering.Compute(x, o);
            True(r.Parts == 2 && r.Rows.Select(w => w.Type + "x" + w.Quantity).SequenceEqual(new[] { "U100x1", "W200x15x1" }), "só as clicadas, marcas seguidas: " + string.Join(",", r.Rows.Select(w => w.Mark + w.Type)));
            True(r.Excluded.Count(e => e.Reason == "fora da seleção na tela") == 2, "as outras ficam fora e sem alterar");
            o.Enabled.Remove(ItemCategory.Beam);
            True(ItemNumbering.Compute(x, o).Rows.Count == 0, "categoria desmarcada continua valendo");
            using var dlg = new NumberingDialog(x, new ItemOptions());
            dlg.PickFromScreen = () => new[] { "1B", "P1" };
            typeof(NumberingDialog).GetMethod("PickParts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(dlg, null);
            True(dlg.Result.Parts == 2 && dlg.Options.OnlyHandles!.Count == 2, "janela usa a seleção feita na tela");
        });

        Run("lista de perfis por numeração: marca, perfil, comprimento e peso; sem numeração = marca vazia", () =>
        {
            static string P(string tn, string dt, string v, string? arg = null) =>
                "{\"technicalName\":\"" + tn + "\",\"declaringType\":\"" + dt + "\"" + (arg != null ? ",\"argument\":\"" + arg + "\"" : "") + ",\"status\":\"Read\",\"rawValue\":" + v + "}";
            static string Bar(string h, string sec, double len, double kg, string? prefix, string? number, string? ua0 = null) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A.StraightBeam\",\"inheritance\":[\"StraightBeam\",\"Beam\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" +
                string.Join(",", new[]
                {
                    P("ProfSectionName", "Beam", "\"" + sec + "\""),
                    P("GetLength", "Beam", len.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    P("GetWeight", "Beam", (kg * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture), "1"),
                    prefix == null ? P("Note", "AtomicElement", "\"\"") : P("PreliminaryPartPrefix", "AtomicElement", "\"" + prefix + "\""),
                    number == null ? P("ItemNumber", "AtomicElement", "\"\"") : P("PreliminaryPartNumber", "AtomicElement", "\"" + number + "\""),
                    P("GetUserAttribute", "AtomicElement", "\"" + (ua0 ?? "") + "\"", "0"),
                }) + "]}";
            Extraction x = DiagnosticImporter.Import(Run_, new[]
            {
                Bar("1", "U100", 1000, 10.6, "IT-", "2"), Bar("2", "U100", 1000, 10.6, "IT-", "2"), Bar("3", "HEA200", 3000, 126.9, "IT-", "1"),
                Bar("4", "U100", 500, 5.3, null, null), Bar("5", "U50", 800, 4, "", "indefinido", "X7"), Bar("6", "U100", 700, 7.4, "IT-", "2"),
            });
            MaterialTable t = MaterialTables.Build(x, MaterialTableKind.Numbered, "T.dwg", ItemTarget.Preliminary);
            True(t.Columns.Select(c => c.Header).SequenceEqual(new[] { "Marca", "Perfil", "Compr. (mm)", "Peso unit. (kg)", "Qtde", "Peso total (kg)" }), "colunas");
            True(t.Rows.Count == 4 && t.Rows[0][0] == "IT-1" && t.Rows[0][1] == "HEA200" && t.Rows[1][0] == "IT-2" && t.Rows[1][4] == "3", "numeradas primeiro, iguais agrupadas: " + string.Join(" / ", t.Rows.Select(r => string.Join("|", r))));
            True(t.Rows[1][2] == "700,0 a 1.000,0" && t.Rows[1][3] == "" && t.Rows[1][5] == "28,60", "mesma marca agrupada, comprimentos diferentes em faixa: " + string.Join("|", t.Rows[1]));
            True(t.Rows[0][2] == "3.000,0" && t.Rows[0][3] == "126,90", "marca de comprimento único mostra comprimento e peso unitário");
            True(t.Rows[2][0] == "" && t.Rows[3][0] == "" && t.Rows[2][1] == "U50" && t.Rows[3][1] == "U100", "sem numeração = marca vazia, com o resto preenchido");
            True(t.Notes.Any(n => n.Contains("2 peça(s) sem numeração")), "nota com a quantidade sem numeração");
            MaterialTable ua = MaterialTables.Build(x, MaterialTableKind.Numbered, "T.dwg", ItemTarget.UserAttribute1);
            True(ua.Rows.Single(r => r[1] == "U50")[0] == "X7" && ua.Rows.Count(r => r[0] == "") == 2 && ua.Rows.Count == 3, "marca lida do atributo do usuário 1");
        });

        Run("listas por numeração: chapas e parafusos separados, marca em branco quando não numerados", () =>
        {
            static string P(string tn, string dt, string v, string? arg = null) =>
                "{\"technicalName\":\"" + tn + "\",\"declaringType\":\"" + dt + "\"" + (arg != null ? ",\"argument\":\"" + arg + "\"" : "") + ",\"status\":\"Read\",\"rawValue\":" + v + "}";
            static string Mk(string? m) => m == null ? P("ItemNumber", "AtomicElement", "\"\"") : P("ItemNumber", "AtomicElement", "\"" + m + "\"");
            static string Pl(string h, double t, double l, double w, double grams, string? m) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A.Plate\",\"inheritance\":[\"Plate\",\"PlateBase\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" + string.Join(",", new[]
                {
                    P("Thickness", "PlateBase", t.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("Length", "PlateBase", l.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    P("Width", "PlateBase", w.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("GetWeight", "PlateBase", grams.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    P("Material", "AtomicElement", "\"S275\""), Mk(m),
                }) + "]}";
            static string Bo(string h, double d, double l, int n, double grams, string? m) =>
                "{\"handle\":\"" + h + "\",\"clrType\":\"A.FinitRectScrewBoltPattern\",\"inheritance\":[\"FinitRectScrewBoltPattern\",\"ScrewBoltPattern\",\"BoltPattern\",\"AtomicElement\",\"FilerObject\"],\"properties\":[" + string.Join(",", new[]
                {
                    P("ScrewDiameter", "ScrewBoltPattern", d.ToString(System.Globalization.CultureInfo.InvariantCulture)), P("ScrewLength", "ScrewBoltPattern", l.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    P("Grade", "ScrewBoltPattern", "\"10.9\""), P("NumberOfScrews", "BoltPattern", n.ToString()), P("GetWeight", "ScrewBoltPattern", grams.ToString(System.Globalization.CultureInfo.InvariantCulture)), Mk(m),
                }) + "]}";
            Extraction x = DiagnosticImporter.Import(Run_, new[]
            {
                Pl("P1", 6.3, 200, 100, 989.1, "CH1"), Pl("P2", 6.3, 300, 100, 1483.65, "CH1"), Pl("P3", 12.5, 400, 400, 15700, "CH2"), Pl("P4", 6.3, 150, 100, 741.8, null),
                Bo("B1", 12, 35, 4, 149.44, "PF1"), Bo("B2", 12, 35, 2, 74.72, "PF1"), Bo("B3", 16, 50, 6, 600, null),
            });
            MaterialTable p = MaterialTables.Build(x, MaterialTableKind.NumberedPlates, "T.dwg", ItemTarget.ItemNumber);
            True(p.Rows.Count == 3 && p.Rows[0][0] == "CH1" && p.Rows[0][4] == "2" && p.Rows[0][3] == "vários", "chapas CH1 agrupadas: " + string.Join(" / ", p.Rows.Select(r => string.Join("|", r))));
            True(p.Rows[1][0] == "CH2" && p.Rows[1][3] == "400 x 400" && p.Rows[1][5] == "15,70", "CH2 com dimensões e peso unitário");
            True(p.Rows[2][0] == "" && p.Rows[2][1] == "6,30" && p.Total![4] == "4" && p.Notes.Single().Contains("1 peça(s) sem numeração"), "chapa sem marca fica em branco, com espessura e peso");
            MaterialTable b = MaterialTables.Build(x, MaterialTableKind.NumberedBolts, "T.dwg", ItemTarget.ItemNumber);
            True(b.Rows.Count == 2 && b.Rows[0][0] == "PF1" && b.Rows[0][1] == "M12 x 35" && b.Rows[0][3] == "6" && b.Rows[0][4] == "0,224", "parafusos PF1 somam a quantidade: " + string.Join("|", b.Rows[0]));
            True(b.Rows[1][0] == "" && b.Rows[1][1] == "M16 x 50" && b.Total![3] == "12", "parafuso sem marca em branco; total");
            True(MaterialTables.Build(x, MaterialTableKind.NumberedBolts, "T.dwg", ItemTarget.Note).Rows.All(r => r[0] == ""), "campo errado = tudo em branco");
        });

        Run("contraventamento: reproduz as medidas do exemplo do SteelX (diagonal 1)", () =>
        {
            var a = new V3(330.0128, 95.7679, 0); var b = new V3(1389.5217, 1353.1876, 0);
            double L = (b - a).Length;
            var p = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbuckleMode = TurnbucklePositionMode.FromCorner1, TurnbuckleReference = TurnbuckleReference.Center, TurnbucklePosition = 1079.8, BoltPlacement = BoltPlacement.FromGussetStart, GussetEndChamfer = 0, BaseChamfer3 = 0, GussetOverlap = 0 };
            BracingResult r = BracingGeometry.Build(a, b, p);
            True(r.Errors.Count == 0, string.Join("; ", r.Errors));
            V3 u = (b - a).Unit;
            double S(V3 pt) => V3.Dot(pt - a, u);
            bool Near(double x, double y, double tol = 0.15) => Math.Abs(x - y) < tol;
            var rods = r.Parts.Where(x => x.Kind == BracingPartKind.Rod).ToList();
            var thr = r.Parts.Where(x => x.Kind == BracingPartKind.ThreadedRod).ToList();
            True(rods.Count == 2 && thr.Count == 2, "2 barras lisas e 2 roscadas");
            True(Near(Math.Min(S(rods[0].Start), S(rods[0].End)), 114.5) && Near(Math.Max(S(rods[0].Start), S(rods[0].End)), 929.8), "barra 1: 114,5 a 929,8");
            True(Near(Math.Min(S(thr[0].Start), S(thr[0].End)), 929.8) && Near(Math.Max(S(thr[0].Start), S(thr[0].End)), 1054.8), "rosca 1: 929,8 a 1054,8");
            True(Near(Math.Min(S(thr[1].Start), S(thr[1].End)), 1104.8) && Near(Math.Max(S(thr[1].Start), S(thr[1].End)), 1229.8), "rosca 2: 1104,8 a 1229,8");
            True(Near(Math.Min(S(rods[1].Start), S(rods[1].End)), 1229.8) && Near(Math.Max(S(rods[1].Start), S(rods[1].End)), L - 114.5), "barra 2 até 114,5 do canto 2");
            var cleat = r.Parts.Single(x => x.Kind == BracingPartKind.Cleat);
            True(Near(S(cleat.Start), 1009.8) && Near(S(cleat.End), 1149.8), "cantoneira 1009,8 a 1149,8");
            var bolts = r.Parts.Where(x => x.Kind == BracingPartKind.Bolt).Select(x => S(x.Origin)).OrderBy(x => x).ToList();
            True(bolts.Count == 2 && Near(bolts[0], 84.5) && Near(bolts[1], L - 84.5), "parafusos a 84,5 dos cantos");
            var welds = r.Parts.Where(x => x.Kind == BracingPartKind.Weld && x.Size == 5).Select(x => S(x.Origin)).OrderBy(x => x).ToList();
            True(Near(welds[0], 164.5) && Near(welds[1], L - 164.5), "solda barra-gusset a 164,5");
            var g = r.Parts.First(x => x.Kind == BracingPartKind.Gusset);
            True(Near(S(g.Polygon[0]), 54.5) && Near(S(g.Polygon[1]), 214.5) && Near(g.Polygon[0].Z, 6.35) && g.Thickness == 6.35, "gusset 54,5 a 214,5, topo em 6,35 (sobre a chapa de base)");
            True(Near(rods[0].Start.Z, 6.35 + 6.35), "eixo da barra apoiado no gusset");
            True(r.Parts.Count(x => x.Kind == BracingPartKind.Nut) == 4 && r.Parts.Count(x => x.Kind == BracingPartKind.Washer) == 4, "porca e arruela dos dois lados de cada chapa de topo");
            True(r.Parts.Count(x => x.Kind == BracingPartKind.SpliceBar) == 4 && r.Parts.Count(x => x.Kind == BracingPartKind.EndPlate) == 2, "talas e chapas de topo");
            // Toda solda e parafuso ligam peças existentes.
            True(r.Parts.Where(x => x.Kind is BracingPartKind.Weld or BracingPartKind.Bolt).All(x => x.Connects.Length >= 2 && x.Connects.All(i => i >= 0 && i < r.Parts.Count && r.Parts[i].Kind is not (BracingPartKind.Weld or BracingPartKind.Bolt))), "conexões válidas");
        });
        Run("contraventamento: parafuso no centro do gusset e da chapa de base, com deslocamento", () =>
        {
            var a = new V3(330.0128, 95.7679, 0); var b = new V3(1389.5217, 1353.1876, 0);
            V3 u = (b - a).Unit, n = V3.Cross(new V3(0, 0, 1), u).Unit;
            double S(V3 pt) => V3.Dot(pt - a, u);
            double N(V3 pt) => V3.Dot(pt - a, n);
            bool Near(double x, double y, double tol = 0.15) => Math.Abs(x - y) < tol;
            V3 Mid(V3[] poly) => poly.Aggregate(new V3(0, 0, 0), (acc, q) => acc + q) * (1.0 / poly.Length);
            foreach (BasePlateAlignment al in new[] { BasePlateAlignment.SupportCorner, BasePlateAlignment.Diagonal })
            {
                var p = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbuckleMode = TurnbucklePositionMode.FromCorner1, TurnbuckleReference = TurnbuckleReference.Center, TurnbucklePosition = 1079.8, BaseAlignment = al, GussetEndChamfer = 0, BaseChamfer3 = 0, GussetOverlap = 0 };
                BracingResult r = BracingGeometry.Build(a, b, p);
                True(r.Errors.Count == 0, string.Join("; ", r.Errors));
                var bolt = r.Parts.Where(x => x.Kind == BracingPartKind.Bolt).OrderBy(x => S(x.Origin)).First();
                V3 gc = Mid(r.Parts.First(x => x.Kind == BracingPartKind.Gusset).Polygon), bc = Mid(r.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon);
                True(Near(S(bolt.Origin), 134.5) && Near(N(bolt.Origin), 0), $"{al}: parafuso no centro do gusset (134,5)");
                True(Near(S(gc), S(bolt.Origin)) && Near(N(gc), N(bolt.Origin)), $"{al}: centro do gusset = parafuso");
                if (al == BasePlateAlignment.Diagonal)
                    True(Near(S(bc), S(bolt.Origin)) && Near(N(bc), N(bolt.Origin)), $"{al}: centro da chapa de base = parafuso");
                else
                {
                    // Compacta: canto no clique, parafuso dentro com pelo menos 1,5 x diâmetro das bordas de fora.
                    V3[] bpoly = r.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon;
                    True(bpoly.Any(q => Near(q.X, a.X) && Near(q.Y, a.Y)), $"{al}: canto da chapa no clique");
                    True(bpoly.Max(q => q.X) - bolt.Origin.X >= 19.05 - 1e-6 && bpoly.Max(q => q.Y) - bolt.Origin.Y >= 19.05 - 1e-6, $"{al}: borda depois do parafuso");
                }
            }
            var q = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbuckleMode = TurnbucklePositionMode.FromCorner1, TurnbuckleReference = TurnbuckleReference.Center, TurnbucklePosition = 1079.8, BoltOffsetAlong = -20, BoltOffsetAcross = 10, GussetOverlap = 0 };
            var bolts = BracingGeometry.Build(a, b, q).Parts.Where(x => x.Kind == BracingPartKind.Bolt).OrderBy(x => S(x.Origin)).ToList();
            double L = (b - a).Length;
            True(Near(S(bolts[0].Origin), 114.5) && Near(N(bolts[0].Origin), 10), "deslocamento no canto 1");
            True(Near(S(bolts[1].Origin), L - 114.5) && Near(N(bolts[1].Origin), -10), "deslocamento espelhado no canto 2");
            True(BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbucklePosition = 1079.8, TurnbuckleReference = TurnbuckleReference.Center, BoltOffsetAcross = 30 }).Errors.Any(e => e.Contains("largura do gusset")), "parafuso fora da largura é recusado");
        });
        Run("contraventamento: chapa de base e gusset já saem chanfrados (como o SteelX)", () =>
        {
            var a = new V3(0, 0, 0); var b = new V3(4000, 3000, 0);
            var parts = BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BoltPlacement = BoltPlacement.FromGussetStart, BaseSizeMode = BasePlateSize.Manual, GussetOverlap = 0 }).Parts;
            var bp = parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon;
            True(bp.Length == 5, "chapa de base com 5 vértices (um canto chanfrado)");
            True(bp.Any(q => Math.Abs(q.X - 150) < 1e-6 && Math.Abs(q.Y - 100) < 1e-6) && bp.Any(q => Math.Abs(q.X - 100) < 1e-6 && Math.Abs(q.Y - 150) < 1e-6), "chanfro de 50 no canto oposto ao clique");
            True(bp.Any(q => q.X == 0 && q.Y == 0), "canto do clique inteiro");
            True(parts.First(x => x.Kind == BracingPartKind.Gusset).Polygon.Length == 6, "gusset com os 2 cantos da ponta chanfrados (10 mm)");
        });
        Run("contraventamento: chapa de base pequena, parafuso no centro da chapa, gusset entra o mínimo, e o chanfro não chega no parafuso", () =>
        {
            var a = new V3(0, 0, 0); var b = new V3(4000, 3000, 0);   // diagonal a 36,87°
            V3 u = (b - a).Unit;
            double S(V3 pt) => V3.Dot(pt - a, u);
            BracingResult Run1(BracingParams q, params SupportStrip[] s) => BracingGeometry.Build(a, b, q, s);
            BracingParams P() => new() { Diagonals = BracingDiagonals.Diagonal1, BaseChamfer3 = 0, GussetEndChamfer = 0 };
            // A diagonal gira um pouco para passar pelo eixo do chanfro (aqui sem chanfro: centro da chapa): medidas com ±0,5.
            double GStart(BracingResult r) => r.Parts.First(x => x.Kind == BracingPartKind.Gusset).Polygon.Min(S);
            // Padrão: chapa 100 x 100 no clique; a diagonal sai dela em x = 100 (t = 125); parafuso no ponto da diagonal mais
            // perto do centro (t = 70) e o gusset começa uma borda antes (70 - 19,05 = 50,95), entrando 74 (≥ b12 = 50).
            BracingResult rc = Run1(P());
            True(rc.Errors.Count == 0, string.Join("; ", rc.Errors));
            var cc = rc.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon;
            True(cc.Min(q => q.X) == 0 && cc.Min(q => q.Y) == 0 && cc.Max(q => q.X) == 100 && cc.Max(q => q.Y) == 100, $"chapa 100 x 100 no canto: {cc.Max(q => q.X)} x {cc.Max(q => q.Y)}");
            True(Math.Abs(GStart(rc) - 50.95) < 0.5, $"gusset começa a 50,95: {GStart(rc):0.##}");
            V3 bolt0 = rc.Parts.First(x => x.Kind == BracingPartKind.Bolt).Origin;
            True(Math.Abs(bolt0.X - 50) < 1e-6 && Math.Abs(bolt0.Y - 50) < 1e-6 && 100 - bolt0.X >= 19.05 - 1e-6 && 100 - bolt0.Y >= 19.05 - 1e-6, $"parafuso no centro da chapa (50, 50): {bolt0.X:0.##}, {bolt0.Y:0.##}");
            True(rc.Parts.First(x => x.Kind == BracingPartKind.Gusset).Polygon.Max(q => q.X) > 150, "o resto do gusset fica fora da chapa");
            True(rc.Parts.Where(x => x.Kind == BracingPartKind.Rod).Min(x => Math.Min(S(x.Start), S(x.End))) > GStart(rc) + 160 - 100 - 0.5, "barra lisa acompanha o gusset");
            // Entrada maior pedida (b12 = 80) e parafuso maior (M20: borda 30 → começa em 70 - 30 = 40).
            double g80 = GStart(Run1(new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseChamfer3 = 0, GussetEndChamfer = 0, GussetOverlap = 80 }));
            True(Math.Abs(g80 - 50.85) < 0.5, $"b12 = 80: com a diagonal no centro o gusset já entra 81 (começa a 50,85): {g80:0.##}");
            double g20 = GStart(Run1(new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseChamfer3 = 0, GussetEndChamfer = 0, BoltDiameter = 20 }));
            True(Math.Abs(g20 - 40) < 0.5, $"parafuso M20: começa em 40: {g20:0.##}");
            // Terça ao lado do canto (paralela a Y, na cota da chapa, face 42 mm antes do clique): a chapa encosta nela e
            // parafuso no centro (t = 36,4) → gusset começa em 17,35.
            var purlin = new SupportStrip(new V3(-79.5, 0, 0), new V3(0, 1, 0), 37.5, 3, -200, 0);
            BracingResult rp = Run1(P(), purlin);
            var pp = rp.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon;
            True(Math.Abs(pp.Min(q => q.X) - (-42)) < 1e-6 && Math.Abs(pp.Max(q => q.X) - 58) < 1e-6, $"encostada na face da terça (x de -42 a 58): {pp.Min(q => q.X)}..{pp.Max(q => q.X)}");
            True(Math.Abs(GStart(rp) - 17.35) < 0.5, $"parafuso no centro da chapa encostada {GStart(rp):0.##}: {GStart(rp):0.##}");
            True(rp.Parts.Any(x => x.Kind == BracingPartKind.Weld && x.SupportTag == 3), "solda da chapa na terça");
            // Com o chanfro b3 (padrão 50), a diagonal passa pelo meio dele nas duas pontas: (75, 75) e (3925, 2925)
            // (±0,2: o chanfro desenhado fica 49, limitado pela borda do parafuso).
            BracingResult rch = Run1(new BracingParams { Diagonals = BracingDiagonals.Diagonal1, GussetEndChamfer = 0 });
            True(rch.Errors.Count == 0, string.Join("; ", rch.Errors));
            var rod = rch.Parts.First(x => x.Kind == BracingPartKind.Rod);
            V3 rd = new V3(rod.End.X - rod.Start.X, rod.End.Y - rod.Start.Y, 0).Unit;
            double Off(double x, double y) => Math.Abs((x - rod.Start.X) * rd.Y - (y - rod.Start.Y) * rd.X);
            True(Off(75, 75) < 0.2 && Off(3925, 2925) < 0.2, $"gusset no eixo do chanfro: desvios {Off(75, 75):0.###} e {Off(3925, 2925):0.###}");
            var gch = rch.Parts.First(x => x.Kind == BracingPartKind.Gusset).Polygon;
            V3 gm = gch.Aggregate(new V3(0, 0, 0), (acc, q) => acc + q) * (1.0 / gch.Length);
            True(Off(gm.X, gm.Y) < 1e-6, "centro do gusset na mesma linha");
            // b12 = 0: modo antigo (recuo b4 = 54,5; chapa do canto até o parafuso + borda).
            var old = Run1(new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseChamfer3 = 0, GussetEndChamfer = 0, GussetOverlap = 0, BoltPlacement = BoltPlacement.FromGussetStart });
            True(Math.Abs(GStart(old) - 54.5) < 1e-6, "b12 = 0: recuo b4");
            var big = BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseChamfer3 = 500 });
            var bolt = big.Parts.First(x => x.Kind == BracingPartKind.Bolt).Origin;
            var bp = big.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon;
            True(bp.Length == 5, "chanfro enorme vira o maior possível");
            V3 p1 = bp[2], p2 = bp[3];
            V3 d = new V3(p2.X - p1.X, p2.Y - p1.Y, 0).Unit;
            double dist = Math.Abs((bolt.X - p1.X) * d.Y - (bolt.Y - p1.Y) * d.X);
            True(dist >= 1.5 * 12.7 - 1e-6, $"furo a pelo menos 1,5 x diâmetro da linha do chanfro: {dist:0.##}");
            // Quadrado de 100 com o furo a 30/30 do canto oposto: o chanfro de 49 cairia no furo; fica no limite.
            var sq = new[] { new V3(0, 0, 0), new V3(100, 0, 0), new V3(100, 100, 0), new V3(0, 100, 0) };
            double c = BracingGeometry.SafeChamfer(sq, 2, 49, new V3(70, 70, 0), 19.05);
            True(Math.Abs(c - (60 - 19.05 * Math.Sqrt(2))) < 1e-6, $"limite do parafuso: {c:0.##}");
        });
        Run("contraventamento: X, opções e validação", () =>
        {
            var a = new V3(0, 0, 3000); var b = new V3(6000, 4000, 7777);
            var p = new BracingParams { TurnbuckleMode = TurnbucklePositionMode.Percent, TurnbucklePosition = 65 };
            BracingResult r = BracingGeometry.Build(a, b, p);
            True(r.Errors.Count == 0 && r.DiagonalLines.Count == 2, "X com 2 diagonais (65%): " + string.Join("; ", r.Errors));
            True(BracingGeometry.Build(a, b, new BracingParams { TurnbuckleMode = TurnbucklePositionMode.Percent, TurnbucklePosition = 50 }).Errors.Any(e => e.Contains("se chocam")), "X a 50%: esticadores no cruzamento são recusados");
            True(r.Parts.Where(x => x.Kind is BracingPartKind.Rod).All(x => Math.Abs(x.Start.Z - (3000 + 6.35 + 6.35)) < 1e-6), "tudo no Z do primeiro ponto (chapa de base abaixo, gusset em cima)");
            var (q1, q2) = r.DiagonalLines[1];
            True(q1.X == 0 && q1.Y == 4000 && q2.X == 6000 && q2.Y == 0, "diagonal 2 entre os outros cantos");
            var cl = r.Parts.Where(x => x.Kind == BracingPartKind.Cleat).ToList();
            True(Math.Abs(((cl[0].Start + cl[0].End) * 0.5 - (a with { Z = 0 }) - new V3(0, 0, cl[0].Start.Z)).Length - 7211.10 * 0.65) < 0.1, "esticador a 65% da diagonal");
            p.BasePlate = false; p.Bolt = false; p.NutsAndWashers = false; p.SpliceBars = false; p.Diagonals = BracingDiagonals.Diagonal2;
            BracingResult r2 = BracingGeometry.Build(a, b, p);
            True(r2.Errors.Count == 0 && !r2.Parts.Any(x => x.Kind is BracingPartKind.BasePlate or BracingPartKind.Bolt or BracingPartKind.Nut or BracingPartKind.Washer or BracingPartKind.SpliceBar), "opções desligadas");
            True(r2.Parts.Where(x => x.Kind == BracingPartKind.Gusset).All(x => Math.Abs(x.Polygon[0].Z - (3000 + 6.35)) < 1e-6), "sem chapa de base, gusset apoiado no Z do ponto");
            p.Bolt = true;
            True(BracingGeometry.Build(a, b, p).Errors.Any(e => e.Contains("chapa de base")), "parafuso sem chapa de base é recusado");
            p.Bolt = false; p.TurnbuckleMode = TurnbucklePositionMode.FromCorner1; p.TurnbucklePosition = 100;
            True(BracingGeometry.Build(a, b, p).Errors.Any(e => e.Contains("gusset do canto 1")), "esticador em cima do gusset é recusado");
            True(BracingGeometry.Build(a, new V3(0, 5000, 0), new BracingParams()).Errors.Any(e => e.Contains("retângulo")), "pontos alinhados são recusados");
            string json = p.ToJson();
            True(BracingParams.FromJson(json).TurnbucklePosition == 100 && BracingParams.FromJson(json).Diagonals == BracingDiagonals.Diagonal2, "parâmetros ida e volta em JSON");
        });

        Run("contraventamento: esticador padrão a 300 mm do ponto clicado (até a ponta)", () =>
        {
            var a = new V3(0, 0, 0); var b = new V3(4000, 3000, 0);
            V3 u = (b - a).Unit; double L = (b - a).Length;
            double S(V3 pt) => V3.Dot(pt - a, u);
            BracingResult r = BracingGeometry.Build(a, b, new BracingParams());
            True(r.Errors.Count == 0, string.Join("; ", r.Errors));
            var c1 = r.Parts.First(x => x.Kind == BracingPartKind.Cleat && x.Diagonal == 1);
            // A diagonal é deslocada para o eixo do chanfro: mede-se ao longo dela, a partir da projeção do clique.
            double A(BracingPart cl, V3 from) { V3 w = (cl.End - cl.Start).Unit; return Math.Min(Math.Abs(V3.Dot(cl.Start - from, w)), Math.Abs(V3.Dot(cl.End - from, w))); }
            True(Math.Abs(A(c1, a) - 300) < 1e-6, "ponta do esticador a 300 mm do ponto 1");
            var p2 = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbuckleFromCorner2 = true };
            var c2 = BracingGeometry.Build(a, b, p2).Parts.Single(x => x.Kind == BracingPartKind.Cleat);
            True(Math.Abs(A(c2, b) - 300) < 1e-6, "a partir do ponto 2: ponta a 300 mm do ponto 2");
            var p3 = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, TurnbuckleReference = TurnbuckleReference.Center };
            var c3 = BracingGeometry.Build(a, b, p3).Parts.Single(x => x.Kind == BracingPartKind.Cleat);
            True(Math.Abs(A(c3, a) + p3.CleatLength / 2 - 300) < 1e-6, "medida até o centro");
            string dir = Path.Combine(Path.GetTempPath(), "pasb-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "old.json");
            File.WriteAllText(f, "{\"TurnbuckleMode\":\"Percent\",\"TurnbucklePosition\":65,\"GussetThickness\":9.5}");
            BracingParams old = BracingSettings.Load(f);
            True(old.TurnbuckleMode == TurnbucklePositionMode.FromCorner1 && old.TurnbucklePosition == 300 && old.GussetThickness == 9.5, "configuração da 0.10.0 migra para 300 mm e mantém o resto");
            BracingSettings.Save(old, f);
            True(BracingSettings.Load(f).TurnbucklePosition == 300, "configuração nova é lida como está");
            Directory.Delete(dir, true);
        });

        Run("contraventamento: viga de apoio recorta a chapa no banzo e ganha solda", () =>
        {
            var a = new V3(0, 0, 0); var b = new V3(4000, 3000, 0);
            // Viga ao longo de X passando pelo canto 1, banzo de 100 mm (meia largura 50).
            var strip = new SupportStrip(new V3(0, 0, 0), new V3(1, 0, 0), 50, 7);
            var p = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BoltPlacement = BoltPlacement.FromGussetStart, GussetEndChamfer = 0, BaseChamfer3 = 0 };
            BracingResult r = BracingGeometry.Build(a, b, p, new[] { strip });
            True(r.Errors.Count == 0, string.Join("; ", r.Errors));
            var bases = r.Parts.Where(x => x.Kind == BracingPartKind.BasePlate).ToList();
            True(bases[0].Polygon.All(q => q.Y >= 50 - 1e-6), "chapa do canto 1 cortada no contato: só fora do banzo, do lado do painel (Y ≥ 50)");
            True(bases[0].Polygon.Count(q => Math.Abs(q.Y - 50) < 1e-6) >= 2, "borda cortada encosta no banzo");
            var above = new SupportStrip(new V3(0, 0, 0), new V3(1, 0, 0), 50, 7, -300, -8);
            var onTop = BracingGeometry.Build(a, b, p, new[] { above }).Parts.First(x => x.Kind == BracingPartKind.BasePlate);
            True(onTop.Polygon.Length == 4 && Math.Abs(onTop.Polygon.Min(q => q.Y)) < 1e-6, "chapa apoiada em cima da viga (sem choque na cota) não é cortada");
            var b0 = BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BoltPlacement = BoltPlacement.FromGussetStart, GussetEndChamfer = 0, BaseChamfer3 = 0, BaseSizeMode = BasePlateSize.Manual }).Parts.First(x => x.Kind == BracingPartKind.BasePlate);
            True(b0.Polygon[0] == new V3(0, 0, 0) && b0.Polygon.All(q => q.X >= -1e-6 && q.Y >= -1e-6 && q.X <= 150 + 1e-6 && q.Y <= 150 + 1e-6), "chapa alinhada à UCS com o canto no clique, para dentro do painel");
            var cham = BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseChamferClick = 20, GussetEndChamfer = 10, BaseChamfer3 = 0 }).Parts;
            True(cham.First(x => x.Kind == BracingPartKind.BasePlate).Polygon.Length == 5 && cham.First(x => x.Kind == BracingPartKind.Gusset).Polygon.Length == 6, "chanfros: a4 na chapa de base e b10 nos 2 cantos do gusset");
            var diagBase = BracingGeometry.Build(a, b, new BracingParams { Diagonals = BracingDiagonals.Diagonal1, BaseAlignment = BasePlateAlignment.Diagonal, BoltPlacement = BoltPlacement.FromGussetStart }).Parts.First(x => x.Kind == BracingPartKind.BasePlate);
            True(diagBase.Polygon.Any(q => q.X < 0), "opção: chapa alinhada à diagonal (centrada)");
            True(bases[1].Polygon.Any(q => Math.Abs(q.Y - 3000) > 60), "canto 2 sem viga: chapa inteira");
            var w = r.Parts.Where(x => x.SupportTag == 7).ToList();
            True(w.Count == 1 && w[0].Kind == BracingPartKind.Weld && r.Parts[w[0].Connects.Single()] == bases[0], "solda da chapa de base na viga");
            True(BracingGeometry.SupportAt(new V3(0, 80, 0), new[] { strip }) == null, "canto fora do banzo não pega a viga");
            var p2 = new BracingParams { Diagonals = BracingDiagonals.Diagonal1, WeldSupportOn = false, ThreadedRodProfile = "X#@§@#ROSCA", CleatRotation = 90, BaseTopBelowClick = 1 };
            BracingResult r2 = BracingGeometry.Build(a, b, p2, new[] { strip });
            True(!r2.Parts.Any(x => x.SupportTag >= 0), "h4 desligada");
            True(r2.Parts.Where(x => x.Kind == BracingPartKind.ThreadedRod).All(x => x.Profile == "X#@§@#ROSCA"), "perfil próprio da barra roscada");
            True(r2.Parts.Single(x => x.Kind == BracingPartKind.Cleat).Angle == 90, "rotação da cantoneira");
            True(Math.Abs(r2.Parts.First(x => x.Kind == BracingPartKind.BasePlate).Polygon[0].Z - (-1)) < 1e-9, "a8: topo da chapa 1 mm abaixo do clique");
        });

        Run("antidobra: mesmo resultado da ligação de referência (3 filas, rígida em cima, 4 tirantes S S D D)", () =>
        {
            // Terças 75x40 (alma 2 mm) a 751 e 1667 mm uma da outra; pórticos a 3285 mm.
            var purlins = new[]
            {
                new PurlinSection(0, 0, 2, -37.5, 37.5, -500, 4000),
                new PurlinSection(1, 751.4, 2, -37.5, 37.5, -500, 4000),
                new PurlinSection(2, 2418.4, 2, -37.5, 37.5, -500, 4000),
            };
            var L2 = new AngleSize(50.8, 50.8, 3.175);
            SagResult r = SagRodGeometry.Build(purlins, 0, 3285, 0, 3285, new SagRodParams(), L2, L2);
            True(r.Errors.Count == 0, "sem erros: " + string.Join("; ", r.Errors));
            True(r.Rows.Count == 3 && Math.Abs(r.Rows[0] - 821.25) < 1e-6 && Math.Abs(r.Rows[2] - 2463.75) < 1e-6, "3 filas iguais");
            int Count(SagPartKind k, string role = "") => r.Parts.Count(x => x.Kind == k && (role == "" || x.Role == role));
            True(Count(SagPartKind.Rod, "Agulha") == 3 && Count(SagPartKind.Rod, "Tirante") == 4, "3 agulhas e 4 tirantes");
            True(Count(SagPartKind.Angle, "Barra rígida") == 3 && Count(SagPartKind.Angle, "Cantoneira de ligação") == 6, "3 rígidas e 6 cantoneiras");
            True(Count(SagPartKind.ThreadedRod) == 14, "14 pontas roscadas");
            True(Count(SagPartKind.Nut) + Count(SagPartKind.Washer) == 56, "56 porcas e arruelas");
            True(Count(SagPartKind.Weld) == 20 && Count(SagPartKind.Bolt) == 6 && Count(SagPartKind.Hole) == 14, "20 soldas, 6 parafusos, 14 furos");
            SagPart needle = r.Parts.First(x => x.Role == "Agulha");
            True(Math.Abs(needle.Start.X - 861.25) < 1e-6, "agulha da entreterça 1 deslocada 40 mm para o pórtico B");
            True(Math.Abs(needle.Start.Y - 26) < 1e-6, "lisa começa 25 mm depois da face da alma");
            SagPart rigid = r.Parts.First(x => x.Role == "Barra rígida");
            True(Math.Abs(rigid.Start.X - (821.25 - 40 + 28)) < 1e-6 && Math.Abs(rigid.Start.Y - (752.4 + 2)) < 1e-6, "rígida: costas a 28 do parafuso, folga 2 da alma");
            var bolt = r.Parts.First(x => x.Kind == SagPartKind.Bolt);
            True(Math.Abs(bolt.Origin.X - 781.25) < 1e-6 && bolt.Purlin == 1, "parafuso na alma da terça 2");
            var ties = r.Parts.Where(x => x.Role == "Tirante").ToList();
            True(Math.Abs(ties[0].Start.X - 100) < 1e-6 && Math.Abs(ties[0].End.X - 721.25) < 1e-6, "tirante 1 sobe: do pórtico A (recuo 100) à fila 1 (100 antes)");
            True(Math.Abs(ties[2].Start.X - 2363.75) < 1e-6 && Math.Abs(ties[2].End.X - 1742.5) < 1e-6, "tirante 3 desce: embaixo perto da fila 3, em cima perto da fila 2");
            True(Math.Abs(ties[0].Start.Y - (752.4 + 20)) < 1e-6, "ponta do tirante 20 mm atrás da alma");
            var thr = r.Parts.First(x => x.Id == ties[0].Id + "_R0");
            True(Math.Abs((thr.End - thr.Start).Length - 75) < 1e-6 && Math.Abs(thr.End.X - thr.Start.X) < 1e-9, "ponta roscada de 75 mm perpendicular à alma");

            var p2 = new SagRodParams { RowMode = SagRowMode.Spacing, RowSpacing = 1500, RigidMode = SagRigidMode.None, NoRodBays = "2", Ties = false, RodSplice = SagSplice.Lap, DoubleCrossed = false };
            SagResult r2 = SagRodGeometry.Build(purlins, 0, 3285, 0, 3285, p2, L2, L2);
            True(r2.Rows.Count == 2 && r2.Parts.Count(x => x.Role == "Agulha") == 2, "espaçamento 1500 em 3285: 2 filas; entreterça 2 sem agulha");
            True(r2.Parts.Count(x => x.Kind == SagPartKind.Weld) == 8, "traspasse: 2 cordões em cada ponta");
            True(SagRodGeometry.ParseBays("1 T 9 x", 4).SetEquals(new[] { 1, 4 }), "lista de entreterças");
            True(SagRodGeometry.Build(purlins.Take(1).ToList(), 0, 3285, 0, 3285, new SagRodParams(), L2, L2).Errors.Count > 0, "uma terça só é recusada");
            var j = SagRodParams.FromJson(new SagRodParams { RowCount = 5, TieDirection = SagTieDirection.Cross }.ToJson());
            True(j.RowCount == 5 && j.TieDirection == SagTieDirection.Cross, "configuração em JSON");

            // Aba 2: modo das rígidas; configuração antiga (só a lista) migra.
            True(SagRodParams.FromJson("{\"SchemaVersion\":1,\"RigidBays\":\"1 T\"}").RigidMode == SagRigidMode.List
                && SagRodParams.FromJson("{\"SchemaVersion\":1,\"RigidBays\":\"\"}").RigidMode == SagRigidMode.None
                && SagRodParams.FromJson("{\"SchemaVersion\":1,\"RigidBays\":\"T\"}").RigidMode == SagRigidMode.TopBay, "lista antiga vira o modo");
            True(new SagRodParams { RigidMode = SagRigidMode.All }.RigidBaySet(2).SetEquals(new[] { 1, 2 })
                && new SagRodParams { RigidMode = SagRigidMode.List, RigidBays = "1" }.RigidBaySet(2).SetEquals(new[] { 1 })
                && new SagRodParams { RigidMode = SagRigidMode.None, RigidBays = "1 T" }.RigidBaySet(2).Count == 0, "modos das rígidas");

            // Agulha em cantoneira: cada entreterça leva a cantoneira com cantoneiras de apoio parafusadas na alma.
            True(SagRodGeometry.IsAngleProfile("AISC 15.0 Angle equal#@§@#L2X2X1/8") && SagRodGeometry.IsAngleProfile("Gerdau L#@§@#L 50x50x5")
                && !SagRodGeometry.IsAngleProfile("AISC RoundBar#@§@#RB 3/8"), "reconhece cantoneira pelo nome");
            var pa = new SagRodParams { RodProfile = "AISC 15.0 Angle equal#@§@#L1-1/2X1-1/2X1/8", RigidMode = SagRigidMode.None, Ties = false };
            SagResult ra = SagRodGeometry.Build(purlins, 0, 3285, 0, 3285, pa, L2, L2, new AngleSize(38.1, 38.1, 3.175));
            True(ra.Errors.Count == 0, string.Join("; ", ra.Errors));
            True(ra.Parts.Count(x => x.Role == "Agulha (cantoneira)" && x.Kind == SagPartKind.Angle && x.Profile == pa.RodProfile) == 6, "6 agulhas em cantoneira (3 filas x 2 entreterças)");
            True(ra.Parts.Count(x => x.Role == "Cantoneira de ligação") == 12 && ra.Parts.Count(x => x.Kind == SagPartKind.Bolt && x.Purlin >= 0) == 12, "12 cantoneiras de apoio parafusadas nas terças");
            True(!ra.Parts.Any(x => x.Kind is SagPartKind.Rod or SagPartKind.ThreadedRod or SagPartKind.Nut), "sem barra redonda, rosca nem porca");
        });

        Run("mão francesa: cantoneira na lateral da terça, chapa soldada no banzo, 2 grupos de parafusos", () =>
        {
            // Terça Ue 127 (V 0..127), banzo U 100x40 com face lateral em U = 50 e topo 500 abaixo da terça.
            var m = new KneeSideInput(127, 50, -500, -540, true, 40);
            var p = new KneeBraceParams();
            var r = new KneeResult();
            foreach (int s in KneeBraceGeometry.SidesOf(p.Sides)) KneeBraceGeometry.BuildSide(p, m, s, r);
            True(r.Errors.Count == 0, "sem erros: " + string.Join("; ", r.Errors));
            True(r.Parts.Count(x => x.Kind == KneePartKind.Brace) == 2 && r.Parts.Count(x => x.Kind == KneePartKind.Plate) == 2, "dois lados");
            KneePart brace = r.Parts.First(x => x.Kind == KneePartKind.Brace && x.Side == 1);
            KneePart pt = r.Parts.First(x => x.Id == "MF_P_PT"), pc = r.Parts.First(x => x.Id == "MF_P_PC");
            True(Math.Abs(pt.Origin.X - 600) < 1e-9 && Math.Abs(pt.Origin.Y - 63.5) < 1e-9 && pt.Origin.Z == 0, "parafuso na alma: 600 do eixo, meio da alma, na face externa");
            True(Math.Abs(pc.Origin.X - 110) < 1e-9 && Math.Abs(pc.Origin.Y - (-455)) < 1e-9, "parafuso da chapa: 60 da face do banzo, 45 acima do topo");
            True(pt.Count == 1 && pc.Count == 1, "1 parafuso de cada lado por padrão");
            True(pt.Connects.Contains("purlin") && pc.Connects.Contains("plate"), "parafusos ligam terça e chapa");
            True(brace.LegB.Z == 1 && Math.Abs(brace.HeelStart.Z) < 1e-9, "aba encostada no plano da alma, a outra saindo para fora (nunca por baixo da terça)");
            V3 d = (brace.End - brace.Start).Unit;
            True(Math.Abs((brace.End - pt.Origin).Length - 25) < 1e-9 && Math.Abs((pc.Origin - brace.Start).Length - 25) < 1e-9, "25 mm do furo às pontas");
            True(Math.Abs(V3.Dot(brace.HeelStart - brace.Start, d)) < 1e-9 && Math.Abs((brace.HeelStart - brace.Start).Length - 22) < 1e-9, "furação automática 22 (55% da aba de 40)");
            KneePart plate = r.Parts.First(x => x.Id == "MF_P_CH");
            True(plate.Polygon.Min(q => q.X) == 50 && plate.Polygon.Max(q => q.X) == 170 && plate.Polygon.Min(q => q.Y) == -540 && plate.Polygon.Max(q => q.Y) == -410,
                "chapa 120 a partir da face do banzo, da base do banzo até 90 acima do topo");
            True(plate.Polygon.Length == 5, "chapa com chanfro");
            True(r.Notes.All(n => !n.Contains("aumentada")), "chapa padrão não cresce: " + string.Join("; ", r.Notes));

            // Mais parafusos na chapa: ela cresce até caber o último furo (borda mínima 1,5 x 12 = 18, também no chanfro).
            var p3 = new KneeBraceParams { Sides = KneeSides.Positive, PlateBoltCount = 3, PlateBoltSpacing = 45 };
            var r3 = new KneeResult();
            KneeBraceGeometry.BuildSide(p3, m, 1, r3);
            True(r3.Errors.Count == 0, "3 parafusos na chapa sem erro: " + string.Join("; ", r3.Errors));
            KneePart pc3 = r3.Parts.Single(x => x.Id == "MF_P_PC");
            KneePart pl3 = r3.Parts.Single(x => x.Id == "MF_P_CH");
            V3 d3 = (r3.Parts.Single(x => x.Kind == KneePartKind.Brace).End - r3.Parts.Single(x => x.Kind == KneePartKind.Brace).Start).Unit;
            V3 last = pc3.Origin + d3 * pc3.Spacing;
            double pu1 = pl3.Polygon.Max(q => q.X), pv1 = pl3.Polygon.Max(q => q.Y);
            True(pc3.Count == 3 && last.X + 18 <= pu1 + 1e-6 && last.Y + 18 <= pv1 + 1e-6, $"último furo dentro da chapa ({last.X:0.#},{last.Y:0.#} em {pu1:0.#},{pv1:0.#})");
            True(r3.Notes.Any(n => n.Contains("aumentada")), "aviso de chapa aumentada");

            // Configuração salva antes (versão 1, chapa 180 e 2 parafusos) volta ao padrão novo só na chapa e nos parafusos.
            string old = "{\"SchemaVersion\":1,\"PurlinBoltDistance\":800,\"PlateLength\":180,\"PlateHeight\":120,\"PurlinBoltCount\":2,\"PlateBoltCount\":2}";
            KneeBraceParams mig = KneeBraceParams.FromJson(old);
            True(mig.PlateLength == 120 && mig.PlateHeight == 90 && mig.PurlinBoltCount == 1 && mig.PlateBoltCount == 1 && mig.PurlinBoltDistance == 800
                && mig.SchemaVersion == KneeBraceParams.CurrentSchema, "configuração antiga migrada");
            KneeBraceParams keep = KneeBraceParams.FromJson(new KneeBraceParams { PlateBoltCount = 2 }.ToJson());
            True(keep.PlateBoltCount == 2, "configuração nova mantém 2 parafusos escolhidos");
            True(r.Parts.Count(x => x.Kind == KneePartKind.Weld) == 2, "uma solda por chapa");

            var p2 = new KneeBraceParams { Sides = KneeSides.Negative, PurlinBoltCount = 2, PlateChamfer = 0, PlateBelowTop = 10 };
            var r2 = new KneeResult();
            foreach (int s in KneeBraceGeometry.SidesOf(p2.Sides)) KneeBraceGeometry.BuildSide(p2, m, s, r2);
            True(r2.Parts.All(x => x.Side == -1) && r2.Parts.Single(x => x.Kind == KneePartKind.Plate).Polygon.Length == 4, "só um lado, chapa retangular");
            True(r2.Parts.Single(x => x.Kind == KneePartKind.Plate).Polygon.Min(q => q.Y) == -510, "chapa desce 10 abaixo do topo");
            KneePart pt2 = r2.Parts.Single(x => x.Id == "MF_N_PT");
            True(pt2.Count == 2 && pt2.Origin.X < 600, "2 parafusos na alma, o primeiro no ponto de 600");

            var bad = new KneeResult();
            KneeBraceGeometry.BuildSide(new KneeBraceParams { PurlinBoltDistance = 100 }, m, 1, bad);
            True(bad.Errors.Count > 0, "mão francesa que não sobe para a terça é recusada");
            True(KneeBraceParams.FromJson(new KneeBraceParams { PurlinBoltDistance = 450 }.ToJson()).PurlinBoltDistance == 450, "configuração em JSON");
        });

        // ------------------------------------------------------------------ ponte local
        await RunAsync("ponte: ida e volta, erro do manipulador e arquivo de descoberta", async () =>
        {
            string info = Path.Combine(Temp, "bridge1.json");
            using (var server = new BridgeServer((m, p, _) => m == "eco"
                       ? Task.FromResult<JsonNode?>(new JsonObject { ["eco"] = p["x"]?.DeepClone() })
                       : throw new BridgeException("não existe"), "teste", info))
            {
                server.Start();
                True(File.Exists(info) && server.Info.Port > 0 && server.Info.Token.Length == 64, "descoberta");
                JsonNode? r = await BridgeClient.CallAsync("eco", new JsonObject { ["x"] = "olá" }, TimeSpan.FromSeconds(10), info);
                True(r!["eco"]!.GetValue<string>() == "olá", "eco com acento");
                string err = "";
                try { await BridgeClient.CallAsync("outro", null, TimeSpan.FromSeconds(10), info); } catch (BridgeException ex) { err = ex.Message; }
                True(err == "não existe", "erro repassado: " + err);
            }
            True(!File.Exists(info), "arquivo apagado ao desligar");
            string off = "";
            try { await BridgeClient.CallAsync("eco", null, TimeSpan.FromSeconds(5), info); } catch (BridgeException ex) { off = ex.Message; }
            True(off.Contains("desligado"), "mensagem de conector desligado");
        });
        await RunAsync("ponte: resultado ainda preso a outro JSON (como o envelope do Pasb.Steel) é devolvido", async () =>
        {
            string info = Path.Combine(Temp, "bridge-parent.json");
            using var server = new BridgeServer((_, _, _) =>
            {
                var envelope = (JsonObject)JsonNode.Parse("""{"ok":true,"result":{"bancos":["AstorBase"]}}""")!;
                return Task.FromResult<JsonNode?>(envelope["result"]);   // nó com pai
            }, "teste", info);
            server.Start();
            JsonNode? r = await BridgeClient.CallAsync("advsteel_list_databases", null, TimeSpan.FromSeconds(10), info);
            True(r!["bancos"]![0]!.GetValue<string>() == "AstorBase", "resultado com pai");
        });
        await RunAsync("ponte: token errado é recusado e a conexão fechada", async () =>
        {
            string info = Path.Combine(Temp, "bridge2.json");
            bool called = false;
            using var server = new BridgeServer((_, _, _) => { called = true; return Task.FromResult<JsonNode?>(null); }, "teste", info);
            server.Start();
            using var c = new TcpClient();
            await c.ConnectAsync("127.0.0.1", server.Info.Port);
            NetworkStream s = c.GetStream();
            await BridgeProtocol.WriteLineAsync(s, new JsonObject { ["token"] = "00", ["id"] = 7, ["method"] = "eco" }, CancellationToken.None);
            string? line = await BridgeProtocol.ReadLineAsync(s, 1 << 16, CancellationToken.None);
            True(line != null && JsonNode.Parse(line)!["error"]!.GetValue<string>() == "Token inválido." && !called, "recusado: " + line);
            string? after = await BridgeProtocol.ReadLineAsync(s, 1 << 16, CancellationToken.None);
            True(after == null, "conexão fechada");
        });
        await RunAsync("ponte: escuta só no endereço local (127.0.0.1)", async () =>
        {
            string info = Path.Combine(Temp, "bridge3.json");
            using var server = new BridgeServer((_, _, _) => Task.FromResult<JsonNode?>(null), "teste", info);
            server.Start();
            var props = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();
            var mine = props.GetActiveTcpListeners().Where(e => e.Port == server.Info.Port).ToList();
            True(mine.Count > 0 && mine.All(e => System.Net.IPAddress.IsLoopback(e.Address)), "somente loopback");
            await Task.CompletedTask;
        });

        // ------------------------------------------------------------------ servidor MCP (em memória)
        await RunAsync("MCP: initialize, ping, tools/list e notificação", async () =>
        {
            var mcp = new McpServer((_, _) => Task.FromResult<JsonNode?>(null));
            JsonNode init = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}"""))!;
            True(init["result"]!["protocolVersion"]!.GetValue<string>() == "2025-06-18" && init["result"]!["capabilities"]!["tools"] != null, "initialize");
            JsonNode other = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}"""))!;
            True(other["result"]!["protocolVersion"]!.GetValue<string>() == McpServer.SupportedProtocolVersions[0], "versão desconhecida → mais recente");
            True(await mcp.HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") == null, "notificação sem resposta");
            JsonNode ping = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":"p","method":"ping"}"""))!;
            True(ping["id"]!.GetValue<string>() == "p" && ping["result"] is JsonObject, "ping");
            JsonNode list = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""))!;
            var names = list["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToArray();
            True(names.SequenceEqual(ToolCatalog.All.Select(t => t.Name)), "lista de ferramentas");
            True(list["result"]!["tools"]![0]!["inputSchema"]!["type"]!.GetValue<string>() == "object", "schema");
        });
        await RunAsync("MCP: erros de protocolo", async () =>
        {
            var mcp = new McpServer((_, _) => Task.FromResult<JsonNode?>(null));
            True((await mcp.HandleAsync("{nao json"))!["error"]!["code"]!.GetValue<int>() == -32700, "parse");
            True((await mcp.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}"""))!["error"]!["code"]!.GetValue<int>() == -32601, "método");
            True((await mcp.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"as_apagar_pecas"}}"""))!["error"]!["code"]!.GetValue<int>() == -32602, "ferramenta fora da lista");
        });
        await RunAsync("MCP: ferramentas de modelagem advsteel_* (mesmos nomes do AdvancedSteelMCP)", async () =>
        {
            string[] expected =
            {
                "status", "list_objects", "get_objects", "get_selection", "model_summary", "bill_of_materials",
                "create_beam", "create_plate", "create_bolts", "create_anchors", "create_weld",
                "set_properties", "transform_objects", "copy_objects", "delete_objects", "add_beam_feature", "run_numbering",
                "select_objects", "set_view", "capture_view", "send_command", "read_sheet_view", "dimension_sheet",
                "search_profiles", "list_databases", "db_query", "run_csharp", "api_help", "reload_plugin",
            };
            var steel = ToolCatalog.All.Where(t => t.Name.StartsWith(ToolCatalog.SteelPrefix)).Select(t => t.Name.Substring(ToolCatalog.SteelPrefix.Length)).ToArray();
            True(steel.OrderBy(s => s).SequenceEqual(expected.OrderBy(s => s)), "conjunto advsteel_*: " + string.Join(",", steel));
            True(ToolCatalog.All.Select(t => t.Name).Distinct().Count() == ToolCatalog.All.Count, "nomes únicos");
            True(ToolCatalog.All.All(t => t.InputSchema["type"]!.GetValue<string>() == "object"), "schemas de objeto");
            True(ToolCatalog.Find("advsteel_delete_objects")!.Destructive && ToolCatalog.Find("advsteel_run_csharp")!.Destructive, "destrutivas marcadas");
            True(ToolCatalog.Find("advsteel_list_objects")!.ReadOnly && !ToolCatalog.Find("advsteel_create_beam")!.ReadOnly, "leitura x escrita");
            True(ToolCatalog.Find("advsteel_run_numbering")!.TimeoutSeconds == 1800, "numeração com 30 min");
            True(ToolCatalog.Find("advsteel_read_sheet_view")!.ReadOnly && !ToolCatalog.Find("advsteel_dimension_sheet")!.ReadOnly, "folha: leitura x cota");
            True(ToolCatalog.SteelMethod("pasb_dimension_sheet") == "dimension_sheet", "apelido da cota");
            var dimRequired = ToolCatalog.Find("advsteel_dimension_sheet")!.InputSchema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            True(dimRequired.SequenceEqual(new[] { "points", "position" }), "cota exige pontos e posição");
            // Apelidos pasb_* da 0.16.0 local: mesmos nomes de antes, mesmo motor das advsteel_*.
            string[] aliases =
            {
                "pasb_overview", "pasb_list_objects", "pasb_get_objects", "pasb_get_selection", "pasb_model_summary", "pasb_bill_of_materials",
                "pasb_create_beam", "pasb_create_plate", "pasb_create_bolts", "pasb_create_anchors", "pasb_create_weld",
                "pasb_set_properties", "pasb_transform_objects", "pasb_copy_objects", "pasb_delete_objects", "pasb_add_beam_feature",
                "pasb_run_numbering", "pasb_select_objects", "pasb_set_view", "pasb_capture_view", "pasb_send_command",
                "pasb_read_sheet_view", "pasb_dimension_sheet",
                "pasb_search_profiles", "pasb_list_databases", "pasb_db_query", "pasb_run_csharp", "pasb_api_help",
            };
            True(aliases.All(a => ToolCatalog.Find(a) != null && ToolCatalog.IsSteel(a)), "apelidos pasb_* publicados e roteados");
            True(ToolCatalog.SteelMethod("pasb_overview") == "status" && ToolCatalog.SteelMethod("pasb_create_beam") == "create_beam", "apelido -> método");
            True(ToolCatalog.SteelMethod("pasb_status") == null && !ToolCatalog.IsSteel("pasb_read_model") && !ToolCatalog.IsSteel("pasb_get_object"), "leituras PASB fora do motor Steel");
            True(ToolCatalog.Find("pasb_reload_plugin") == null, "sem apelido do reload");
            True(ToolCatalog.Find("pasb_delete_objects")!.Destructive && !ToolCatalog.Find("pasb_create_beam")!.ReadOnly, "anotações dos apelidos");
            var mcp = new McpServer((_, _) => Task.FromResult<JsonNode?>(null));
            JsonNode list = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}"""))!;
            JsonNode del = list["result"]!["tools"]!.AsArray().First(t => t!["name"]!.GetValue<string>() == "advsteel_delete_objects")!;
            True(del["annotations"]!["destructiveHint"]!.GetValue<bool>(), "destructiveHint publicado");
        });
        await RunAsync("MCP: advsteel_capture_view devolve imagem PNG + texto sem o base64", async () =>
        {
            string? called = null;
            var mcp = new McpServer((m, _) => { called = m; return Task.FromResult<JsonNode?>(new JsonObject { ["png_base64"] = "iVBORw0KGgo=", ["width"] = 10 }); });
            JsonNode r = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"advsteel_capture_view","arguments":{"width":640}}}"""))!;
            JsonArray content = r["result"]!["content"]!.AsArray();
            True(called == "advsteel_capture_view", "repassa o nome");
            True(content[0]!["type"]!.GetValue<string>() == "image" && content[0]!["data"]!.GetValue<string>() == "iVBORw0KGgo=" && content[0]!["mimeType"]!.GetValue<string>() == "image/png", "imagem");
            True(content[1]!["type"]!.GetValue<string>() == "text" && !content[1]!["text"]!.GetValue<string>().Contains("png_base64") && content[1]!["text"]!.GetValue<string>().Contains("\"width\":10"), "texto sem base64");
        });
        await RunAsync("MCP: falha da ponte vira resultado com isError", async () =>
        {
            var mcp = new McpServer((_, _) => throw new BridgeException("O Conector IA está desligado."));
            JsonNode r = (await mcp.HandleAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"pasb_status","arguments":{}}}"""))!;
            True(r["result"]!["isError"]!.GetValue<bool>() && r["result"]!["content"]![0]!["text"]!.GetValue<string>().Contains("desligado"), "isError");
        });

        // ------------------------------------------------------------------ ponta a ponta: Pasb.Mcp.exe real + ponte + Advance Steel falso
        await RunAsync("ponta a ponta: Pasb.Mcp.exe ↔ ponte ↔ manipulador falso", async () =>
        {
            string exe = FindMcpExe();
            string info = Path.Combine(Temp, "bridge-e2e.json");
            string outPath = Path.Combine(Temp, "e2e.ifc");
            int calls = 0;
            using var server = new BridgeServer((m, p, ct) =>
            {
                Interlocked.Increment(ref calls);
                // Mesmo roteamento do plugin, sem Advance Steel: o modelo vem do diagnóstico sintético.
                JsonNode? r = m switch
                {
                    ToolCatalog.Status => new JsonObject { ["connected"] = true, ["document"] = "Teste.dwg" },
                    ToolCatalog.ReadModel => ConnectorLogic.Summarize(Model(), Temp, true, p["max_objects"]?.GetValue<int>() ?? 300, null),
                    ToolCatalog.GetObject => ConnectorLogic.DescribeObject(Model(), p["handle"]!.GetValue<string>(), true),
                    ToolCatalog.ExportIfc => ConnectorLogic.Export(Model(), ConnectorLogic.ApplyExportParameters(new ExportSettings(), p, 0.001, out _), 0.001, Temp),
                    _ => throw new BridgeException("Ferramenta desconhecida"),
                };
                return Task.FromResult<JsonNode?>(r);
            }, "teste", info);
            server.Start();

            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            };
            psi.Environment["PASB_BRIDGE_INFO"] = info;
            using Process proc = Process.Start(psi)!;
            try
            {
                async Task<JsonNode> Rpc(string json)
                {
                    await proc.StandardInput.WriteLineAsync(json);
                    await proc.StandardInput.FlushAsync();
                    string? line = await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    return JsonNode.Parse(line ?? throw new Exception("sem resposta; stderr: " + proc.StandardError.ReadToEnd()))!;
                }
                JsonNode init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"teste","version":"1"}}}""");
                True(init["result"]!["serverInfo"]!["name"]!.GetValue<string>() == "pasb", "initialize");
                await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
                JsonNode st = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"pasb_status","arguments":{}}}""");
                True(!st["result"]!["isError"]!.GetValue<bool>() && st["result"]!["structuredContent"]!["document"]!.GetValue<string>() == "Teste.dwg", "status");
                JsonNode rm = await Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"pasb_read_model","arguments":{"max_objects":5}}}""");
                True(rm["result"]!["structuredContent"]!["totalObjects"]!.GetValue<int>() == 2, "ler modelo");
                JsonNode go = await Rpc("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"pasb_get_object","arguments":{"handle":"2f1"}}}""");
                True(go["result"]!["structuredContent"]!["class"]!.GetValue<string>().EndsWith("Plate"), "ler objeto");
                JsonNode miss = await Rpc("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"pasb_get_object","arguments":{"handle":"ABC"}}}""");
                True(miss["result"]!["isError"]!.GetValue<bool>(), "objeto inexistente → isError");
                string args = new JsonObject { ["output_path"] = outPath, ["georeference"] = "sirgas", ["utm_zone"] = 22, ["hemisphere"] = "S", ["target_point"] = new JsonArray(500000, 7400000, 800), ["target_unit"] = "m" }.ToJsonString();
                JsonNode ex = await Rpc("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"pasb_export_ifc","arguments":""" + args + "}}");
                True(!ex["result"]!["isError"]!.GetValue<bool>() && File.Exists(outPath), "exportar: " + ex.ToJsonString());
                string ifc = File.ReadAllText(outPath);
                True(ifc.Contains("IFCMAPCONVERSION(") && ifc.Contains("EPSG:31982"), "georreferência SIRGAS 22S no IFC");
                JsonNode again = await Rpc("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"pasb_export_ifc","arguments":""" + args + "}}");
                True(again["result"]!["isError"]!.GetValue<bool>() && again["result"]!["content"]![0]!["text"]!.GetValue<string>().Contains("já existe"), "não sobrescreve sem permissão");
                True(calls == 6, "chamadas à ponte: " + calls);
            }
            finally
            {
                proc.StandardInput.Close();
                if (!proc.WaitForExit(5000)) proc.Kill();
            }
            True(proc.ExitCode == 0 || proc.HasExited, "MCP encerra quando a entrada fecha");
        });
    }

    private static string FindMcpExe()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "PluginAdvanceSteelBrunno.slnx"))) d = d.Parent;
        if (d == null) throw new Exception("raiz do repositório não encontrada");
        foreach (string cfg in new[] { "Release", "Debug" })
        {
            string p = Path.Combine(d.FullName, "src", "Pasb.Mcp", "bin", cfg, "net10.0", "Pasb.Mcp.exe");
            if (File.Exists(p)) return p;
        }
        throw new Exception("Pasb.Mcp.exe não compilado");
    }

    private static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("ok    " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FALHA " + name + ": " + ex.Message); }
    }

    private static async Task RunAsync(string name, Func<Task> t)
    {
        try { await t(); _passed++; Console.WriteLine("ok    " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FALHA " + name + ": " + ex.Message); }
    }

    private static void True(bool c, string what) { if (!c) throw new Exception(what); }

    private static void Throws(Action a, string what)
    {
        try { a(); } catch (BridgeException) { return; }
        throw new Exception("esperava erro: " + what);
    }
}
