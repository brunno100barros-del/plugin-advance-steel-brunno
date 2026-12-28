using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Pasb.Georeferencing;
using Pasb.IfcExport;
using Pasb.Model;
using Pasb.Ui;

namespace Pasb.Ui.Tests;

internal static class Program
{
    private static int _failed, _passed;

    [STAThread]
    private static int Main()
    {
        Run("números com vírgula ou ponto", () =>
        {
            True(ExportSettings.TryParseNumber("7400000,25", out double a) && a == 7400000.25, "vírgula");
            True(ExportSettings.TryParseNumber("500000.5", out double b) && b == 500000.5, "ponto");
            True(!ExportSettings.TryParseNumber("abc", out _), "inválido");
        });
        Run("configuração padrão: sem georreferência, todos os objetos", () =>
        {
            var s = new ExportSettings { OutputPath = @"C:\x\modelo.ifc" };
            True(s.Validate().Count == 0, string.Join("; ", s.Validate()));
            True(s.ToGeoParameters(0.001) is null, "sem geo");
            True(s.ToExportOptions(0.001).IncludedGroups!.Count == ObjectGroups.All.Length, "todos os grupos");
        });
        Run("validação: sem objetos, arquivo inválido e UTM implausível", () =>
        {
            var s = new ExportSettings { OutputPath = "saida.txt", Geo = GeoChoice.Sirgas, TargetX = 10, TargetY = 10 };
            foreach (var k in s.Groups.Keys.ToList()) s.Groups[k] = false;
            var e = s.Validate();
            True(e.Any(x => x.Contains("tipo de objeto")) && e.Any(x => x.Contains(".ifc")) && e.Any(x => x.Contains("Easting")), string.Join("; ", e));
        });
        Run("SIRGAS: parâmetros e azimuto convertido em rotação", () =>
        {
            var s = new ExportSettings
            {
                Geo = GeoChoice.Sirgas, UtmZone = 23, Hemisphere = Hemisphere.South, BaseX = 1000, BaseY = 2000,
                TargetX = 500000, TargetY = 7400000, TargetZ = 800, AngleMode = AngleInput.Azimuth, AngleDegrees = 30,
                OutputPath = @"C:\x\a.ifc",
            };
            GeoParameters g = s.ToGeoParameters(0.001)!;
            True(g.Mode == GeoMode.SirgasUtm && g.UtmZone == 23 && g.RotationDegrees == -30 && g.ModelPoint.X == 1000, "parâmetros");
            True(s.Validate().Count == 0, string.Join("; ", s.Validate()));
        });
        Run("coordenadas reais em milímetros viram metros", () =>
        {
            var s = new ExportSettings
            {
                Geo = GeoChoice.Local, LocalCrsName = "Obra", TargetUnit = TargetUnit.Millimeters,
                TargetX = 12500, TargetY = -3000, TargetZ = 800, OutputPath = @"C:\x\mm.ifc",
            };
            GeoParameters g = s.ToGeoParameters(0.001)!;
            True(Math.Abs(g.TargetPoint.X - 12.5) < 1e-12 && Math.Abs(g.TargetPoint.Y + 3) < 1e-12 && Math.Abs(g.TargetPoint.Z - 0.8) < 1e-12, "conversão");
            // UTM digitado em mm: 500 000 m = 500 000 000 mm deve continuar plausível.
            var u = new ExportSettings
            {
                Geo = GeoChoice.Sirgas, UtmZone = 22, TargetUnit = TargetUnit.Millimeters,
                TargetX = 500000000, TargetY = 7400000000, OutputPath = @"C:\x\mm.ifc",
            };
            True(u.Validate().Count == 0, string.Join("; ", u.Validate()));
            True(new ExportSettings().TargetUnit == TargetUnit.Meters, "padrão em metros");
        });
        Run("janela: unidade das coordenadas reais é lida e devolvida", () =>
        {
            var s = new ExportSettings { Geo = GeoChoice.Local, LocalCrsName = "L", TargetUnit = TargetUnit.Millimeters, TargetX = 1234.5, OutputPath = @"C:\x\u.ifc" };
            using var dlg = new ExportDialog(s);
            True(dlg.Collect(true) && dlg.Settings.TargetUnit == TargetUnit.Millimeters && dlg.Settings.TargetX == 1234.5, "milímetros preservado");
            ComboBox unit = (ComboBox)typeof(ExportDialog).GetField("_unit", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dlg)!;
            unit.SelectedIndex = 0;
            True(dlg.Collect(true) && dlg.Settings.TargetUnit == TargetUnit.Meters, "troca para metros");
            True(dlg.Settings.GeoInPlacement && dlg.Settings.ToExportOptions(0.001).GeoInPlacement, "posição aplicada por padrão");
            var s3 = new ExportSettings { Geo = GeoChoice.Local, LocalCrsName = "L", GeoInPlacement = false, OutputPath = @"C:\x\u.ifc" };
            using var dlg3 = new ExportDialog(s3);
            True(dlg3.Collect(true) && !dlg3.Settings.GeoInPlacement, "desmarcado preservado");
        });
        Run("janela da lista de material: opções, altura e memória", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), "pasb-ml-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var s = new MaterialListSettings { Anchors = false };
                using (var dlg = new MaterialListDialog(s, 50))
                {
                    True(dlg.Collect() && dlg.ChosenTextHeight == 50 && s.TextHeight == 0, "sugestão aceita continua acompanhando a escala");
                    True(s.Detailed && s.ProfileSummary && !s.Anchors, "marcações preservadas");
                    TextBox hb = (TextBox)typeof(MaterialListDialog).GetField("_height", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dlg)!;
                    hb.Text = "35,5";
                    True(dlg.Collect() && dlg.ChosenTextHeight == 35.5 && s.TextHeight == 35.5, "altura digitada");
                    hb.Text = "abc";
                    True(!dlg.Collect() && dlg.LastErrors.Any(e => e.Contains("Altura")), "altura inválida");
                }
                s.Save(path);
                MaterialListSettings r = MaterialListSettings.Load(path);
                True(!r.Anchors && r.TextHeight == 35.5, "ida e volta");
                var none = new MaterialListSettings { Detailed = false, ProfileSummary = false, Bolts = false, Anchors = false, Plates = false };
                using var d2 = new MaterialListDialog(none, 2.5);
                True(!d2.Collect() && d2.LastErrors.Any(e => e.Contains("ao menos")), "nenhuma tabela marcada");
            }
            finally { File.Delete(path); }
        });
        Run("identidade Coordix: paleta, ícones e cabeçalho", () =>
        {
            True(Brand.Ink == System.Drawing.ColorTranslator.FromHtml("#12151a") && Brand.Copper == System.Drawing.ColorTranslator.FromHtml("#a84d1c")
                 && Brand.CopperDark == System.Drawing.ColorTranslator.FromHtml("#de7d43") && Brand.Iris == System.Drawing.ColorTranslator.FromHtml("#9a5a32"), "paleta");
            foreach (int size in new[] { 16, 32 })
            foreach (bool eye in new[] { false, true })
            {
                byte[] png = Brand.RibbonIconPng("IFC", size, eye, eye ? Brand.Ok : null);
                True(png.Length > 100 && png[1] == (byte)'P' && png[2] == (byte)'N' && png[3] == (byte)'G', $"PNG {size} {eye}");
                using var img = System.Drawing.Image.FromStream(new MemoryStream(png));
                True(img.Width == size && img.Height == size, "tamanho do ícone");
            }
            using var icon = Brand.AppIcon(512);
            True(icon.GetPixel(256, 256).A > 0 && icon.GetPixel(0, 0).A == 0, "ícone do app: cartão com cantos arredondados");
            True(Brand.SansFamily.Length > 0 && Brand.MonoFamily.Length > 0, "fontes resolvidas: " + Brand.SansFamily + " / " + Brand.MonoFamily);
            using var d = new ExportDialog(new ExportSettings { OutputPath = @"C:\x\a.ifc" }, "0.7.1");
            True(d.BackColor == Brand.BgDark && d.Controls.OfType<Panel>().Any(p => p.Dock == DockStyle.Top && p.Height == 64), "janela com fundo e cabeçalho Coordix");
        });
        Run("janela de importação IFC: níveis com cor, tipos e escolha", () =>
        {
            var scan = new Pasb.IfcImport.Model.IfcScan
            {
                File = @"C:\x\obra.ifc", Schema = "Ifc4", UnitsPerMetre = 1000,
                Types = { new() { Name = "IfcColumn", Count = 8 }, new() { Name = "IfcBeam", Count = 2 }, new() { Name = "IfcOpeningElement", Count = 2 } },
                Storeys = { new() { Key = "A", Name = "Térreo", Elevation = 0, Count = 6 }, new() { Key = "B", Name = "Cobertura", Elevation = 6000, Count = 4 } },
            };
            var s = new ImportSettings { StoreyColors = { ["Cobertura"] = 140 } };
            using var dlg = new ImportDialog(s, (_, _, _) => scan);
            True(!dlg.Collect() && dlg.LastErrors.Any(e => e.Contains("Abra")), "sem arquivo não importa");
            dlg.LoadScan(scan);
            True(dlg.Collect() && dlg.Choice != null, string.Join("; ", dlg.LastErrors));
            ImportChoice c = dlg.Choice!;
            True(c.StoreyKeys.SequenceEqual(new[] { "A", "B" }) && c.Types.SequenceEqual(new[] { "IfcColumn", "IfcBeam" }), "tudo marcado (aberturas fora da lista)");
            True(c.StoreyColors["A"] == Pasb.IfcImport.Model.ImportNaming.StoreyColor(0) && c.StoreyColors["B"] == 140, "cor padrão e cor lembrada pelo nome do nível");
            True(s.StoreyColors["Térreo"] == c.StoreyColors["A"], "cor do nível guardada nas opções");
            True(c.Settings.Geometry == ImportGeometry.Solid && c.Settings.LayerMode == ImportLayerMode.ByStorey && c.Settings.ColorMode == ImportColorMode.ByStorey, "padrões");
            DataGridView storeys = (DataGridView)typeof(ImportDialog).GetField("_storeys", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dlg)!;
            storeys.Rows[0].Cells[0].Value = false;
            CheckBox openings = (CheckBox)typeof(ImportDialog).GetField("_openings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dlg)!;
            openings.Checked = true;
            True(dlg.Collect() && dlg.Choice!.StoreyKeys.SequenceEqual(new[] { "B" }) && dlg.Choice.Types.Contains("IfcOpeningElement"), "nível desmarcado e aberturas incluídas");
            storeys.Rows[1].Cells[0].Value = false;
            True(!dlg.Collect() && dlg.LastErrors.Any(e => e.Contains("nível")), "nenhum nível marcado");
            True(ImportDialog.FriendlyName("IfcColumn") == "Pilares" && ImportDialog.FriendlyName("IfcFooBar") == "FooBar", "nomes amigáveis");
            True(Aci.ToColor(1) == System.Drawing.Color.FromArgb(255, 0, 0) && Aci.ToColor(5) == System.Drawing.Color.FromArgb(0, 0, 255), "cores ACI básicas");
        });
        Run("janela de IFCs vinculados: situação, vários arquivos e ações", () =>
        {
            IfcLinkRow[] rows = LinkRows();
            True(rows[1].NeedsUpdate && rows[1].StatusText == "Precisa atualizar" && rows[2].StatusText == "IFC não encontrado" && rows[3].StatusText == "Descarregado", "situações");
            True(rows[0].PositionText == "0,0,0" && rows[1].PositionText == "Fora do lugar", "posição");
            True(IfcLinkDialog.Summary(rows).Contains("4 IFC(s)") && IfcLinkDialog.Summary(rows).Contains("1 para atualizar") && IfcLinkDialog.Summary(rows).Contains("1 não encontrado"), IfcLinkDialog.Summary(rows));
            IfcLinkDialog Open(Action<IfcLinkDialog> setup)
            {
                var d = new IfcLinkDialog(rows, new ImportSettings { Geometry = ImportGeometry.Mesh }) { StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000), ShowInTaskbar = false };
                d.Shown += (_, _) => d.BeginInvoke(new Action(() => { setup(d); if (d.Visible) d.Close(); }));
                d.ShowDialog();
                return d;
            }
            static void Click(IfcLinkDialog d, string field) => ((Button)typeof(IfcLinkDialog).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(d)!).PerformClick();
            using (IfcLinkDialog d = Open(d => { d.Browse = many => many ? new[] { "a.ifc", "b.ifc", "c.ifc" } : Array.Empty<string>(); Click(d, "_add"); }))
                True(d.Action == IfcLinkAction.Add && d.Files.Count == 3 && d.Origin == Pasb.IfcImport.Model.LinkOrigin.IfcOrigin && d.Settings.Geometry == ImportGeometry.Mesh, "adicionar 3 de uma vez, origem 0,0,0");
            using (IfcLinkDialog d = Open(d => { d.SelectRows("1", "2"); Click(d, "_update"); })) True(d.Action == IfcLinkAction.Update && d.Ids.SequenceEqual(new[] { "1", "2" }), "atualizar seleção");
            using (IfcLinkDialog d = Open(d => Click(d, "_updateAll"))) True(d.Ids.Count == 4, "atualizar todos");
            using (IfcLinkDialog d = Open(d => { d.SelectRows("4"); Click(d, "_load"); })) True(d.Action == IfcLinkAction.Load, "carregar o descarregado");
            using (IfcLinkDialog d = Open(d => { d.SelectRows("1"); d.Confirm = _ => false; Click(d, "_remove"); })) True(d.Action == IfcLinkAction.Close, "desvincular pede confirmação");
            using (IfcLinkDialog d = Open(d => { d.SelectRows("2"); Click(d, "_show"); })) True(d.Action == IfcLinkAction.Visibility && d.Ids.Single() == "2", "níveis e tipos de um IFC");
            using (IfcLinkDialog d = Open(d => { d.SelectRows("1", "2"); Click(d, "_show"); })) True(d.Action == IfcLinkAction.Close, "um IFC por vez");
            True(rows[0].NameText.StartsWith('▼') && rows[0].NameText.Contains("parcial") && !rows[1].NameText.Contains("parcial"), "nome com a seta");
            True(IfcLinkToast.Detail(new[] { "a.ifc" }) == "a.ifc foi modificado." && IfcLinkToast.Detail(new[] { "a", "b", "c", "d" }) == "a, b, c e mais 1 foram modificados.", "texto do aviso");
        });
        Run("níveis e tipos de um IFC vinculado", () =>
        {
            using var d = new IfcLinkFilterDialog("ARQ.ifc", FilterContents(), new[] { "Cobertura", "Nível antigo" }, new[] { "IfcDoor" });
            True(d.Collect() && d.HiddenStoreys.OrderBy(x => x).SequenceEqual(new[] { "Cobertura", "Nível antigo" }) && d.HiddenTypes.Single() == "IfcDoor", "abre como estava e lembra o que não existe nesta revisão");
            d.Check("Cobertura", true); d.Check("Térreo", false); d.Check("IfcDoor", true);
            True(d.Collect() && d.HiddenStoreys.OrderBy(x => x).SequenceEqual(new[] { "Nível antigo", "Térreo" }) && d.HiddenTypes.Count == 0, string.Join(",", d.HiddenStoreys));
            d.Check("IfcDoor", false); d.Check("IfcWall", false);
            True(!d.Collect(), "não deixa ocultar tudo");
        });
        Run("vínculo pela georreferência da exportação", () =>
        {
            // Projeto em coordenadas de obra, a 500 km da origem: ida pela exportação e volta pelo vínculo.
            var s = new ExportSettings
            {
                Geo = GeoChoice.Local, BaseX = 10000, BaseY = 9000, BaseZ = 10000, TargetUnit = TargetUnit.Millimeters,
                TargetX = 500012345, TargetY = 3004567, TargetZ = 25000, AngleMode = AngleInput.Azimuth, AngleDegrees = 7.25, OutputPath = @"X:\obra\Obra.ifc",
            };
            double[] m = LinkGeoreference.FromExport(s, @"C:\p\Obra.dwg", 0.001)!;
            Point3 t = Georeference.ToTarget(s.ToGeoParameters(0.001)!, new Point3(0, 0, 0));
            Console.WriteLine($"      origem do desenho na obra: {t}");
            var o = Pasb.IfcImport.Model.MeshPackage.Apply(m, t.X, t.Y, t.Z);
            True(Math.Abs(o.x) < 1e-6 && Math.Abs(o.y) < 1e-6 && Math.Abs(o.z) < 1e-6, "origem do desenho: " + o);
            var b = Pasb.IfcImport.Model.MeshPackage.Apply(m, 500012.345, 3004.567, 25.0);
            True(Math.Abs(b.x - 10) < 1e-5 && Math.Abs(b.y - 9) < 1e-5 && Math.Abs(b.z - 10) < 1e-5, "ponto base: " + b);
            True(LinkGeoreference.FromExport(s, @"C:\p\Outro.dwg", 0.001) == null, "configuração de outro desenho não vale");
            using var with = new IfcLinkDialog(LinkRows(), new ImportSettings(), hasGeoreference: true, origin: Pasb.IfcImport.Model.LinkOrigin.Georeference);
            using var without = new IfcLinkDialog(LinkRows(), new ImportSettings(), origin: Pasb.IfcImport.Model.LinkOrigin.Georeference);
            True(with.Origin == Pasb.IfcImport.Model.LinkOrigin.Georeference && without.Origin != Pasb.IfcImport.Model.LinkOrigin.Georeference, "opção só quando existe");
        });
        Run("modo local exige nome do sistema", () =>
        {
            var s = new ExportSettings { Geo = GeoChoice.Local, LocalCrsName = "", OutputPath = @"C:\x\a.ifc" };
            True(s.Validate().Any(x => x.Contains("nome")), "nome obrigatório");
        });
        Run("salvar e carregar configuração (ida e volta)", () =>
        {
            string p = Path.Combine(Path.GetTempPath(), "pasb-settings-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var s = new ExportSettings { ProjectName = "Obra Teste", Geo = GeoChoice.Local, LocalCrsName = "Eixo A", TargetX = 12.5, OutputPath = @"C:\x\b.ifc" };
                s.Groups[ObjectGroups.Welds] = false;
                s.Save(p);
                ExportSettings r = ExportSettings.Load(p);
                True(r.ProjectName == "Obra Teste" && r.Geo == GeoChoice.Local && r.LocalCrsName == "Eixo A" && r.TargetX == 12.5, "campos");
                True(!r.Groups[ObjectGroups.Welds] && r.Groups[ObjectGroups.Beams], "grupos");
            }
            finally { File.Delete(p); }
        });
        Run("arquivo de configuração corrompido volta ao padrão", () =>
        {
            string p = Path.Combine(Path.GetTempPath(), "pasb-bad-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, "{ isto não é json");
            try { True(ExportSettings.Load(p).Geo == GeoChoice.None, "padrão"); } finally { File.Delete(p); }
        });
        Run("janela: abre os valores e devolve o que foi lido", () =>
        {
            var s = new ExportSettings
            {
                ProjectName = "P1", Geo = GeoChoice.Sirgas, UtmZone = 24, TargetX = 500000, TargetY = 7400000.5,
                AngleDegrees = 12.25, OutputPath = @"C:\x\c.ifc",
            };
            s.Groups[ObjectGroups.Joints] = false;
            using var dlg = new ExportDialog(s, "0.4.0");
            True(dlg.Collect(validate: true), string.Join("; ", dlg.LastErrors));
            True(dlg.Settings.ProjectName == "P1" && dlg.Settings.UtmZone == 24 && dlg.Settings.TargetY == 7400000.5 && dlg.Settings.AngleDegrees == 12.25, "valores");
            True(!dlg.Settings.Groups[ObjectGroups.Joints], "grupo desmarcado preservado");
            // Grupos de opções independentes (bug visto na imagem da janela: Rotação desmarcava SIRGAS).
            True(dlg.Settings.Geo == GeoChoice.Sirgas && dlg.Settings.Format == "IFC4" && dlg.Settings.Scope == ExportScope.Model
                 && dlg.Settings.AngleMode == AngleInput.Rotation, "grupos de opção independentes");
            var s2 = new ExportSettings { Geo = GeoChoice.Local, LocalCrsName = "L", Scope = ExportScope.Selection, AngleMode = AngleInput.Azimuth, OutputPath = @"C:\x\e.ifc" };
            using var dlg2 = new ExportDialog(s2);
            True(dlg2.Collect(true) && dlg2.Settings.Geo == GeoChoice.Local && dlg2.Settings.Scope == ExportScope.Selection && dlg2.Settings.AngleMode == AngleInput.Azimuth,
                "combinação local + seleção + azimute");
        });
        Run("janela: valor digitado inválido gera erro", () =>
        {
            var s = new ExportSettings { Geo = GeoChoice.Local, LocalCrsName = "X", OutputPath = @"C:\x\c.ifc" };
            using var dlg = new ExportDialog(s);
            TextBox tx = (TextBox)typeof(ExportDialog).GetField("_tx", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dlg)!;
            tx.Text = "abc";
            True(!dlg.Collect(validate: true) && dlg.LastErrors.Any(e => e.Contains("X / E")), "erro de número");
        });
        Run("exportador respeita o filtro de objetos", () =>
        {
            const string run = """{"insunits":"Millimeters"}""";
            const string plate = """{"handle":"C7","clrType":"A.Plate","inheritance":["Plate","PlateBase","AtomicElement","FilerObject"],"properties":[]}""";
            const string weld = """{"handle":"D5","clrType":"A.WeldLine","inheritance":["WeldLine","WeldPattern","AtomicElement","FilerObject"],"properties":[]}""";
            Extraction x = DiagnosticImporter.Import(run, new[] { plate, weld });
            var s = new ExportSettings { OutputPath = @"C:\x\d.ifc" };
            s.Groups[ObjectGroups.Welds] = false;
            string ifc = IfcExporter.Export(x, s.ToExportOptions(0.001), out ExportReport r);
            True(ifc.Contains("=IFCPLATE(") && !ifc.Contains("=IFCFASTENER("), "solda filtrada");
            True(r.SkippedByCategory["filtrado:weld"] == 1, "relatório");
            True(ifc.Contains("IFCSITE(") && ifc.Contains("'Site'"), "nome do site");
        });

        // ---------------------------------------------------------------- Classe IFC (PASB_CLASSE_IFC)
        var beamDef = new IfcOverride("IfcBeam", "BEAM");
        var plateDef = new IfcOverride("IfcPlate", "SHEET");
        var laje = new IfcOverride("IfcSlab", "FLOOR", "LAJE STEELDECK");
        Run("classe IFC: valores atuais = gravado, senão o padrão da exportação", () =>
        {
            var e = IfcClassEdit.FromParts(new[] { new IfcClassPart(null, beamDef), new IfcClassPart(null, beamDef) });
            True(e.IfcClass == IfcField.Of("IfcBeam") && e.PredefinedType == IfcField.Of("BEAM") && e.ObjectType == IfcField.Of(null), "duas vigas no padrão");
            var s = IfcClassEdit.FromParts(new[] { new IfcClassPart(laje, beamDef) });
            True(s.IfcClass.Value == "IfcSlab" && s.PredefinedType.Value == "FLOOR" && s.ObjectType.Value == "LAJE STEELDECK", "gravado vence o padrão");
        });
        Run("classe IFC: valores diferentes viram VAR e VAR mantém o de cada peça", () =>
        {
            var parts = new[] { new IfcClassPart(laje, beamDef), new IfcClassPart(null, beamDef), new IfcClassPart(null, plateDef) };
            var e = IfcClassEdit.FromParts(parts);
            True(e.IfcClass.Varies && e.PredefinedType.Varies && e.ObjectType.Varies, "três VAR");
            True(e.IfcClass.ToString() == "VAR", "texto VAR");
            True(e.Validate(parts) is null, "tudo VAR é válido");
            True(parts.All(p => e.StoredFor(p) == p.Stored), "tudo VAR não muda nada (padrão continua sem XData)");
            // Só a descrição muda: cada peça mantém classe e tipo.
            var ot = e with { ObjectType = IfcField.Of("Nível +3,00") };
            True(ot.StoredFor(parts[0]) == new IfcOverride("IfcSlab", "FLOOR", "Nível +3,00"), "laje mantém classe");
            True(ot.StoredFor(parts[2]) == new IfcOverride("IfcPlate", "SHEET", "Nível +3,00"), "chapa ganha descrição");
            // Descrição vazia (não VAR) apaga as descrições.
            var clear = e with { ObjectType = IfcField.Of(null) };
            True(clear.StoredFor(parts[0]) == new IfcOverride("IfcSlab", "FLOOR"), "descrição apagada");
        });
        Run("classe IFC: igual ao padrão sem descrição não grava XData", () =>
        {
            var p = new IfcClassPart(laje, beamDef);
            True(new IfcClassEdit(IfcField.Of("IfcBeam"), IfcField.Of("BEAM"), IfcField.Of(null)).StoredFor(p) is null, "volta ao padrão");
            True(new IfcClassEdit(IfcField.Of("IfcBeam"), IfcField.Of("BEAM"), IfcField.Of("V1")).StoredFor(p) == new IfcOverride("IfcBeam", "BEAM", "V1"), "com descrição grava");
        });
        Run("classe IFC: tipo VAR inválido na classe nova é recusado com a contagem", () =>
        {
            var parts = new[] { new IfcClassPart(null, beamDef), new IfcClassPart(null, plateDef) };
            string? err = new IfcClassEdit(IfcField.Of("IfcMember"), IfcField.Var, IfcField.Of(null)).Validate(parts);
            True(err is not null && err.Contains("IfcMember") && err.Contains("de 2 peça(s)"), err ?? "sem erro");
            string? ud = new IfcClassEdit(IfcField.Var, IfcField.Of("USERDEFINED"), IfcField.Var).Validate(parts);
            True(ud is not null && ud.Contains("USERDEFINED"), "USERDEFINED sem descrição");
        });
        Run("classe IFC: tipos oferecidos com VAR", () =>
        {
            var mixed = new[] { new IfcClassPart(null, beamDef), new IfcClassPart(laje, beamDef) };
            True(IfcClassDialog.TypeItems(null, mixed).SequenceEqual(new[] { "VAR", "USERDEFINED", "NOTDEFINED" }), string.Join(",", IfcClassDialog.TypeItems(null, mixed)));
            var purlins = new[] { new IfcClassPart(new IfcOverride("IfcMember", "PURLIN"), beamDef), new IfcClassPart(new IfcOverride("IfcMember", "BRACE"), beamDef) };
            True(IfcClassDialog.TypeItems("IfcMember", purlins)[0] == "VAR", "tipos diferentes válidos na classe: VAR");
            True(IfcClassDialog.TypeItems("IfcSlab", purlins)[0] == "FLOOR", "tipos que não existem na classe: sem VAR");
            True(IfcClassDialog.TypeItems("IfcBeam", new[] { new IfcClassPart(null, beamDef) })[0] == "BEAM", "um tipo só: sem VAR");
        });
        Run("janela Classe IFC abre com os valores atuais da peça", () =>
        {
            using var d = new IfcClassDialog(new[] { new IfcClassPart(laje, beamDef) });
            True(d.ClassText.StartsWith("IfcSlab", StringComparison.Ordinal) && d.TypeText == "FLOOR" && d.GetObjectTypeText() == "LAJE STEELDECK",
                 $"{d.ClassText} / {d.TypeText} / {d.GetObjectTypeText()}");
            using var p = new IfcClassDialog(new[] { new IfcClassPart(null, plateDef) });
            True(p.ClassText.StartsWith("IfcPlate", StringComparison.Ordinal) && p.TypeText == "SHEET" && p.GetObjectTypeText() == "", "chapa no padrão");
            True(IfcClassDialog.StateText(new[] { new IfcClassPart(null, plateDef) }).Contains("Padrão da exportação: IfcPlate.SHEET"), "resumo");
        });
        Run("janela Classe IFC: seleção mista mostra VAR e aplicar mantém cada peça", () =>
        {
            var parts = new[] { new IfcClassPart(laje, beamDef), new IfcClassPart(null, plateDef) };
            using var d = new IfcClassDialog(parts);
            True(d.ClassText.StartsWith("VAR", StringComparison.Ordinal) && d.TypeText == "VAR" && d.GetObjectTypeText() == "VAR", $"{d.ClassText} / {d.TypeText} / {d.GetObjectTypeText()}");
            True(d.TryApply() && d.Result is { } r && r.IfcClass.Varies && r.PredefinedType.Varies && r.ObjectType.Varies, "tudo VAR");
            True(parts.All(p => d.Result!.StoredFor(p) == p.Stored), "nada muda");
            // Atalho "Laje" com descrição VAR: classe e tipo para todas, descrição de cada uma.
            d.ChooseForTest("IfcSlab", "FLOOR");
            True(d.TryApply() && d.Result!.StoredFor(parts[1]) == new IfcOverride("IfcSlab", "FLOOR") && d.Result.StoredFor(parts[0]) == laje, "laje para as duas");
            d.SetObjectTypeText("");
            True(d.TryApply() && d.Result!.ObjectType == IfcField.Of(null), "descrição apagada para todas");
        });
        Run("lista de peças alteradas: ordem, voltar ao padrão e selecionar", () =>
        {
            var store = new System.Collections.Generic.List<IfcClassListRow>
            {
                new("1F0", "StraightBeam", "W200X15", laje),
                new("A2", "StraightBeam", "W200X15", laje),
                new("3C", "Plate", "Chapa 6,3 mm", new IfcOverride("IfcMember", "PURLIN")),
            };
            var resetCalls = new System.Collections.Generic.List<string>();
            using var d = new IfcClassListDialog(() => store.ToList(), hs =>
            {
                resetCalls.AddRange(hs); store.RemoveAll(r => hs.Contains(r.Handle)); return $"{hs.Count} peça(s) de volta ao padrão";
            });
            // A ListView só guarda seleção com a janela criada (fora da tela).
            d.StartPosition = FormStartPosition.Manual; d.Location = new System.Drawing.Point(-3000, -3000); d.ShowInTaskbar = false; d.Show(); Application.DoEvents();
            True(d.Rows.Select(r => r.Handle).SequenceEqual(new[] { "3C", "A2", "1F0" }), "ordem: classe, depois handle numérico: " + string.Join(",", d.Rows.Select(r => r.Handle)));
            True(d.StatusText.Contains("2 IfcSlab.FLOOR") && d.StatusText.Contains("1 IfcMember.PURLIN"), d.StatusText);
            d.SelectRows("A2", "3C");
            d.ResetSelectedForTest();
            True(resetCalls.OrderBy(h => h).SequenceEqual(new[] { "3C", "A2" }) && d.Rows.Count == 1 && d.StatusText.StartsWith("2 peça(s) de volta", StringComparison.Ordinal), d.StatusText);
            d.SelectRows("1F0");
            d.ChooseForTest();
            True(d.Action == IfcClassListAction.Select && d.SelectedHandles.SequenceEqual(new[] { "1F0" }), "selecionar no desenho");
            True(IfcClassListRow.Summary(Array.Empty<IfcClassListRow>()).StartsWith("Nenhuma", StringComparison.Ordinal), "lista vazia");
        });

        // Opcional: imagens das janelas Classe IFC (PASB_SCREENSHOT_IFC=pasta).
        if (Environment.GetEnvironmentVariable("PASB_SCREENSHOT_IFC") is { Length: > 0 } dir)
        {
            void Shot(Form f, string name)
            {
                f.StartPosition = FormStartPosition.Manual; f.Location = new System.Drawing.Point(-3000, -3000); f.ShowInTaskbar = false;
                f.Show(); Application.DoEvents();
                using var bmp = new System.Drawing.Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
                f.Close();
            }
            using (var d = new IfcClassDialog(new[] { new IfcClassPart(laje, beamDef), new IfcClassPart(null, plateDef) }, "0.15.4")) Shot(d, "classe-ifc-var.png");
            using (var d = new IfcClassDialog(new[] { new IfcClassPart(laje, beamDef) }, "0.15.4")) Shot(d, "classe-ifc-uma.png");
            var shotRows = new[] { new IfcClassListRow("1F0", "StraightBeam", "W200X15", laje), new IfcClassListRow("3C", "Plate", "Chapa 6,3 mm", new IfcOverride("IfcMember", "PURLIN")) };
            using (var d = new IfcClassListDialog(() => shotRows, _ => "", "0.15.4")) Shot(d, "classe-ifc-lista.png");
            using (var d = new IfcLinkDialog(LinkRows(), new ImportSettings { Geometry = ImportGeometry.Mesh }, "", "0.20.0")) Shot(d, "ifc-vinculados.png");
            using (var d = new IfcLinkFilterDialog("ARQ-Escola.ifc", FilterContents(), new[] { "Cobertura" }, new[] { "IfcDoor" }, "0.20.0")) Shot(d, "ifc-niveis-tipos.png");
            using (var d = new IfcLinkToast(new[] { "ARQ-Escola-R03.ifc" }, _ => { })) Shot(d, "ifc-aviso.png");
            Console.WriteLine("imagens: " + dir);
        }

        // Opcional: imagem da janela para conferência visual (PASB_SCREENSHOT=caminho.png).
        if (Environment.GetEnvironmentVariable("PASB_SCREENSHOT") is { Length: > 0 } shot)
        {
            var s = new ExportSettings { Geo = GeoChoice.Sirgas, UtmZone = 22, TargetX = 500000, TargetY = 7400000, TargetZ = 800, BaseX = 1000, BaseY = 2000, OutputPath = @"C:\Users\...\Documents\Portal-copia.ifc" };
            using var dlg = new ExportDialog(s, "0.4.0");
            dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new System.Drawing.Point(-3000, -3000); dlg.ShowInTaskbar = false;
            dlg.Show(); Application.DoEvents();
            using var bmp = new System.Drawing.Bitmap(dlg.Width, dlg.Height);
            dlg.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, dlg.Width, dlg.Height));
            bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
            dlg.Close();
            Console.WriteLine("imagem: " + shot);
        }

        Console.WriteLine($"{_passed} passaram, {_failed} falharam");
        return _failed == 0 ? 0 : 1;
    }

    private static Pasb.IfcImport.Model.LinkContents FilterContents() => new()
    {
        Storeys = { new() { Name = "Térreo", Elevation = 0, Count = 210 }, new() { Name = "Superior", Elevation = 3.5, Count = 180 }, new() { Name = "Cobertura", Elevation = 7.2, Count = 40 } },
        Types = { new() { Name = "IfcWall", Count = 250 }, new() { Name = "IfcDoor", Count = 180 } },
    };

    private static IfcLinkRow[] LinkRows()
    {
        var when = new DateTime(2026, 12, 28, 13, 0, 0, DateTimeKind.Utc);
        const Pasb.IfcImport.Model.LinkOrigin o = Pasb.IfcImport.Model.LinkOrigin.IfcOrigin;
        return new[]
        {
            new IfcLinkRow("1", "ARQ-Escola.ifc", Pasb.IfcImport.Model.LinkState.UpToDate, false, true, true, o, @"X:\Obra\ARQ\ARQ-Escola.ifc", when, true),
            new IfcLinkRow("2", "HID-Escola.ifc", Pasb.IfcImport.Model.LinkState.Outdated, false, true, false, o, @"X:\Obra\HID\HID-Escola.ifc", when),
            new IfcLinkRow("3", "ELE-Escola.ifc", Pasb.IfcImport.Model.LinkState.Missing, false, true, true, Pasb.IfcImport.Model.LinkOrigin.Site, @"X:\Obra\ELE\ELE-Escola.ifc", when),
            new IfcLinkRow("4", "FUN-Escola.ifc", Pasb.IfcImport.Model.LinkState.UpToDate, false, false, false, o, @"X:\Obra\FUN\FUN-Escola.ifc", when),
        };
    }

    private static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("ok    " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FALHA " + name + ": " + ex.Message); }
    }

    private static void True(bool c, string what) { if (!c) throw new Exception(what); }
}
