using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AdvanceSteel.CADAccess;
using Autodesk.AdvanceSteel.CADLink.Database;
using Autodesk.AdvanceSteel.ConstructionTypes;
using Autodesk.AdvanceSteel.Modelling;
using Autodesk.AdvanceSteel.Profiles;
using Pasb.Connector;
using AsMatrix = Autodesk.AdvanceSteel.Geometry.Matrix3d;
using AsPlane = Autodesk.AdvanceSteel.Geometry.Plane;
using AsPoint = Autodesk.AdvanceSteel.Geometry.Point3d;
using AsVector = Autodesk.AdvanceSteel.Geometry.Vector3d;
using Unit = Autodesk.AdvanceSteel.DotNetRoots.Units.Unit;

namespace Pasb.Joints;

/// <summary>Números das mensagens da ligação mão francesa no banco AstCrtlDb. Iguais em bundle/Register-NativeJoints.ps1.</summary>
internal static class KneeIds
{
    public const int Sheet = 880200;
    public const int PageGeneral = 880201, PageBrace = 880202, PagePlate = 880203, PagePurlinBolts = 880204, PagePlateBolts = 880205;
    public const int PromptPurlin = 880220, PromptChord = 880221;
}

/// <summary>
/// Ligação nativa "PASB - Mão francesa". Entradas: a terça e o banzo inferior da tesoura. Cria, de um ou dos dois lados
/// da tesoura, a mão francesa (cantoneira ou perfil) parafusada na lateral (alma) da terça e numa chapa soldada no banzo.
/// A geometria é de <see cref="KneeBraceGeometry"/>; aqui a terça e o banzo são medidos e as peças são criadas.
/// </summary>
// ComVisible + Guid = ClassID registrado em HRLDefinition (bundle/Register-NativeJoints.ps1). Sem isso a ligação é criada
// e recalcula, mas o Advance Steel não abre a janela de parâmetros (editar ligação cai nas propriedades da peça).
[System.Runtime.InteropServices.ComVisible(true)]
[System.Runtime.InteropServices.Guid("5D7A1E93-2B6C-4C08-9F35-A84E1B6D2C71")]
public sealed class KneeBraceJoint : IRule
{
    // Começa com a última configuração usada (também quando a ligação é criada pela API, sem os cliques).
    private KneeBraceParams _p = LoadLastSettings();

    // Sistema da terça: X ao longo dela, Z na altura da alma (para cima), Y = Z x X. Origem no eixo da terça, no plano da tesoura.
    private V3 _o, _x = new(1, 0, 0), _y = new(0, 1, 0), _z = new(0, 0, 1);

    public ObjectId JointId { get; set; } = null!;

    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PASB", "mao-francesa-settings.json");

    // ------------------------------------------------------------------ entrada

    public void Query(IUI ui)
    {
        _p = LoadLastSettings();
        Beam? purlin = Pick(ui, KneeIds.PromptPurlin);
        if (purlin == null) { Log("--- seleção cancelada na terça"); throw new QueryCancelledException("terça"); }
        Beam? chord = Pick(ui, KneeIds.PromptChord);
        if (chord == null || chord.Handle == purlin.Handle) { Log("--- seleção cancelada no banzo"); throw new QueryCancelledException("banzo"); }
        Log($"--- nova ligação: terça {purlin.Handle}, banzo {chord.Handle}");
        if (DatabaseManager.Open(JointId) is IJoint jnt)
            jnt.SetInputObjects(new List<FilerObject> { purlin, chord }, new[] { 1, 1 });
        JointHandoff.Publish(JointId);
    }

    private static Beam? Pick(IUI ui, int prompt)
    {
        try
        {
            ui.ClassFilter.Reset();
            ui.ClassFilter.AppendAcceptedBaseClass(FilerObject.eObjectType.kBeam);
            FilerObject? o = ui.SelectObject(prompt, true, out eUIErrorCodes err);
            if (err == eUIErrorCodes.kUINormal) return o as Beam;
        }
        catch (Exception ex) { Log("clique falhou: " + ex.Message); }
        return null;
    }

    private static KneeBraceParams LoadLastSettings()
    {
        try { if (File.Exists(SettingsFile)) return KneeBraceParams.FromJson(File.ReadAllText(SettingsFile)); }
        catch (Exception) { }
        return new KneeBraceParams();
    }

    private void SaveLastSettings()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!); File.WriteAllText(SettingsFile, _p.ToJson()); }
        catch (Exception) { }
    }

    // ------------------------------------------------------------------ parâmetros

    public void Save(IFiler filer)
    {
        filer.WriteVersion(1);
        ParamFiler<KneeBraceParams>.Write(filer, _p);
    }

    public void Load(IFiler filer)
    {
        filer.ReadVersion();
        _p = ParamFiler<KneeBraceParams>.Read(filer);
    }

    public string GetTableName() => "";

    public void GetRulePages(IRuleUIBuilder b)
    {
        b.SheetPromptId = KneeIds.Sheet;
        const string dll = "PasbJoints.dll";
        var mm = Unit.eUnitType.kDistance;
        void Num(int page, string label, string prop) => b.AddTextBox(page, label, prop, typeof(double), mm);
        void Int(int page, string label, string prop) => b.AddTextBox(page, label, prop, typeof(int));
        void Check(int page, string label, string prop) => b.AddCheckBox(page, label, prop);
        void Choice(int page, string label, string prop, params string[] items) => b.AddSelectorCustom(page, label, prop, typeof(int), items);
        void Profile(int page, string label, string prop) => b.AddSelector(page, IRuleUIBuilder.eSelectorType.kProfile, label, prop, Enumerable.Empty<string>());
        void Material(int page, string label, string prop) => b.AddSelector(page, IRuleUIBuilder.eSelectorType.kMaterial, label, prop, Enumerable.Empty<string>());

        int g = b.BuildRulePage(KneeIds.PageGeneral, -1, dll, "pasb_mf_geral.png");
        Choice(g, "1 - Lados da tesoura", nameof(KneeBraceParams.Sides), "Os dois lados", "Só no sentido da terça (+)", "Só no sentido contrário (-)");
        Num(g, "2 - Eixo da tesoura ao parafuso na terça", nameof(KneeBraceParams.PurlinBoltDistance));
        Num(g, "3 - Altura do parafuso na alma (0 = meio)", nameof(KneeBraceParams.PurlinBoltHeight));
        Check(g, "4 - Mão francesa na vertical (pé no nó do montante)", nameof(KneeBraceParams.VerticalBrace));

        int m = b.BuildRulePage(KneeIds.PageBrace, -1, dll, "pasb_mf_barra.png");
        Profile(m, "1 - Perfil da mão francesa", nameof(KneeBraceParams.BraceProfile));
        Material(m, "2 - Material", nameof(KneeBraceParams.BraceMaterial));
        Num(m, "3 - Quina ao furo (0 = 55% da aba)", nameof(KneeBraceParams.BraceGauge));
        Choice(m, "4 - Quina da cantoneira", nameof(KneeBraceParams.Heel), "Embaixo da linha de furos", "Em cima da linha de furos");
        Num(m, "5 - Furo à ponta de cima", nameof(KneeBraceParams.TopEndDistance));
        Num(m, "6 - Furo à ponta de baixo", nameof(KneeBraceParams.BottomEndDistance));

        int c = b.BuildRulePage(KneeIds.PagePlate, -1, dll, "pasb_mf_chapa.png");
        Num(c, "1 - Espessura", nameof(KneeBraceParams.PlateThickness));
        Material(c, "2 - Material", nameof(KneeBraceParams.PlateMaterial));
        Num(c, "3 - Comprimento (ao longo da terça)", nameof(KneeBraceParams.PlateLength));
        Num(c, "4 - Altura acima do banzo", nameof(KneeBraceParams.PlateHeight));
        Num(c, "5 - Desce abaixo do topo (0 = até a base)", nameof(KneeBraceParams.PlateBelowTop));
        Num(c, "6 - Folga até a face do banzo", nameof(KneeBraceParams.PlateGap));
        Num(c, "7 - Chanfro do canto (0 = sem)", nameof(KneeBraceParams.PlateChamfer));
        Num(c, "8 - Furo: distância da face do banzo", nameof(KneeBraceParams.PlateBoltFromChord));
        Num(c, "9 - Furo: altura acima do banzo", nameof(KneeBraceParams.PlateBoltHeight));
        Num(c, "10 - Espessura da solda", nameof(KneeBraceParams.WeldSize));
        Check(c, "Solda de oficina (desmarcado = montagem)", nameof(KneeBraceParams.WeldsInShop));

        int bt = b.BuildRulePage(KneeIds.PagePurlinBolts, -1, dll, "pasb_mf_paraf_terca.png");
        b.AddBoltSelector(bt, "Parafuso na terça", nameof(KneeBraceParams.PurlinBoltStandard), nameof(KneeBraceParams.PurlinBoltGrade),
            nameof(KneeBraceParams.PurlinBoltDiameter), nameof(KneeBraceParams.PurlinBoltSet));
        Int(bt, "1 - Nº de parafusos", nameof(KneeBraceParams.PurlinBoltCount));
        Num(bt, "2 - Espaçamento", nameof(KneeBraceParams.PurlinBoltSpacing));
        Num(bt, "3 - Folga do furo", nameof(KneeBraceParams.PurlinBoltTolerance));

        int bc = b.BuildRulePage(KneeIds.PagePlateBolts, -1, dll, "pasb_mf_paraf_chapa.png");
        b.AddBoltSelector(bc, "Parafuso na chapa", nameof(KneeBraceParams.PlateBoltStandard), nameof(KneeBraceParams.PlateBoltGrade),
            nameof(KneeBraceParams.PlateBoltDiameter), nameof(KneeBraceParams.PlateBoltSet));
        Int(bc, "1 - Nº de parafusos", nameof(KneeBraceParams.PlateBoltCount));
        Num(bc, "2 - Espaçamento", nameof(KneeBraceParams.PlateBoltSpacing));
        Num(bc, "3 - Folga do furo", nameof(KneeBraceParams.PlateBoltTolerance));
    }

    // ------------------------------------------------------------------ criação

    public void CreateObjects()
    {
        if (DatabaseManager.Open(JointId) is not IJoint jnt) return;
        _sig = null;   // parâmetros podem ter mudado desde o último cálculo (Load)
        var created = new List<CreatedObjectInformation>();
        bool ok = true;
        try
        {
            List<Beam> inputs = jnt.InputObjects.OfType<Beam>().ToList();
            if (inputs.Count < 2) { Log($"sem a terça e o banzo ({inputs.Count} entrada(s)): nada a criar"); jnt.SetCreatedObjects(created, true); return; }   // status de falha trava o comando de grupo de juntas
            Beam purlin = inputs[0], chord = inputs[1];
            Log($"--- recalculando: terça {purlin.Handle}, banzo {chord.Handle}");
            if (!SetPurlinFrame(purlin, chord)) { jnt.SetCreatedObjects(created, false); return; }
            var (webY, webOut, z0, z1) = MeasurePurlin(purlin);
            // Altura do parafuso na alma: com a mão francesa vertical, é nessa altura que o plano dela toca a alma.
            double vBolt = _p.PurlinBoltHeight > 0 ? _p.PurlinBoltHeight : (z1 - z0) / 2;
            var (cxMin, cxMax, czMin, czMax) = MeasureChord(chord, _o + _y * webY + _z * (z0 + vBolt));
            AngleSize leg = MeasureAngle(_p.BraceProfile, out bool isAngle);

            var res = new KneeResult();
            var frames = new Dictionary<int, (V3 o, V3 u, V3 v, V3 w)>();
            foreach (int side in KneeBraceGeometry.SidesOf(_p.Sides))
            {
                // Sistema do lado: origem na face externa da alma, no plano da tesoura, na face de baixo da terça.
                V3 u = _x * side, v = _z, w = _y * webOut;
                V3 o = _o + _y * webY + _z * z0;
                if (_p.VerticalBrace)
                {
                    // Plano vertical que contém a linha da terça e toca a face da alma na altura do parafuso: em terça
                    // girada a alma é inclinada e o pé da mão francesa escorregaria para longe do nó do montante.
                    var up = new V3(0, 0, 1);
                    V3 vv = up - u * V3.Dot(up, u);
                    if (vv.Length > 1e-6)
                    {
                        v = vv.Unit;
                        V3 ww = w - v * V3.Dot(w, v) - u * V3.Dot(w, u);
                        w = ww.Unit;
                        V3 onWeb = _o + _y * webY + _z * (z0 + vBolt);
                        o = onWeb - v * vBolt;
                    }
                }
                frames[side] = (o, u, v, w);
                double face = side > 0 ? cxMax : -cxMin;
                double vTop = (czMax - o.Z) / v.Z, vBot = (czMin - o.Z) / v.Z;
                var input = new KneeSideInput(z1 - z0, face, vTop, vBot, isAngle, isAngle ? Math.Max(leg.LegA, leg.LegB) : 0);
                Log($"lado {side}: alma Y {webY:0.##} (para fora {webOut}), terça Z {z0:0.#}..{z1:0.#}, banzo face U {face:0.#}, topo V {vTop:0.#}, base V {vBot:0.#}");
                KneeBraceGeometry.BuildSide(_p, input, side, res);
            }
            foreach (string err in res.Errors) Log("erro: " + err);
            foreach (string note in res.Notes) Log("aviso: " + note);
            if (res.Errors.Count > 0) ok = false;
            else { ok = Create(res, frames, purlin, chord, isAngle, created); SaveLastSettings(); }
            Log($"parâmetros {ParamSignature()}: {_p.BraceProfile}, chapa {_p.PlateThickness} ({_p.PlateLength} x {_p.PlateHeight}), parafusos {_p.PurlinBoltCount}/{_p.PlateBoltCount}");
        }
        catch (Exception ex) { ok = false; Log("falha: " + ex); }
        jnt.SetCreatedObjects(created, ok);
        // Caixa cinza no layer da terça (o AS põe no layer corrente, que pode estar desligado: aí não dá para editar).
        try
        {
            string layer = jnt.InputObjects.OfType<Beam>().FirstOrDefault()?.Layer ?? "";
            Log(JointBox.MoveToLayer(JointId, layer));
        }
        catch (Exception ex) { Log("caixa: " + ex.Message); }
    }

    /// <summary>Sistema da terça e origem no cruzamento do eixo da terça com o plano vertical do banzo.</summary>
    private bool SetPurlinFrame(Beam purlin, Beam chord)
    {
        V3 ps = V(purlin.GetPointAtStart()), pe = V(purlin.GetPointAtEnd());
        _x = (pe - ps).Unit;
        AsMatrix m = purlin.GetMatProfToWCS();
        V3 o0 = V(new AsPoint(0, 0, 0).TransformBy(m)), px = V(new AsPoint(1, 0, 0).TransformBy(m)) - o0, py = V(new AsPoint(0, 1, 0).TransformBy(m)) - o0;
        using ProfileType prof = purlin.GetProfType();
        prof.GetGeomExtents(out AsPoint min, out AsPoint max);
        V3 h = (max.y - min.y) >= (max.x - min.x) ? py : px;       // a maior medida da seção é a altura da alma
        h = (h - _x * V3.Dot(h, _x)).Unit;
        if (h.Z < 0) h = h * -1;
        _z = h;
        _y = V3.Cross(_z, _x).Unit;

        V3 cs = V(chord.GetPointAtStart()), ce = V(chord.GetPointAtEnd());
        V3 cd = ce - cs;
        V3 nc = V3.Cross(cd, new V3(0, 0, 1));
        if (nc.Length < 1e-6) { Log("o banzo é vertical"); return false; }
        nc = nc.Unit;
        double den = V3.Dot(_x, nc);
        if (Math.Abs(den) < 0.2) { Log("a terça é paralela ao banzo"); return false; }
        double t = V3.Dot(cs - ps, nc) / den;
        _o = ps + _x * t;
        Log($"terça: X {_x} Z {_z}; cruzamento com o plano do banzo em {_o}");
        return true;
    }

    /// <summary>Alma da terça no sistema da terça: Y da face externa, lado de fora (+1/-1) e altura (Z0..Z1).</summary>
    private (double webY, int webOut, double z0, double z1) MeasurePurlin(Beam beam)
    {
        List<(double y, double z)> sec = Section(beam);
        double y0 = sec.Min(q => q.y), y1 = sec.Max(q => q.y), z0 = sec.Min(q => q.z), z1 = sec.Max(q => q.z);
        const double tol = 0.5;
        double Span(double side)
        {
            double best = 0;
            for (int i = 0; i < sec.Count; i++)
            {
                var (p, q) = (sec[i], sec[(i + 1) % sec.Count]);
                if (Math.Abs(p.y - side) < tol && Math.Abs(q.y - side) < tol) best = Math.Max(best, Math.Abs(p.z - q.z));
            }
            return best;
        }
        double sMin = Span(y0), sMax = Span(y1);
        // Alma = lado com aresta reta cobrindo quase toda a altura; a face externa dela é a lateral da terça.
        bool atMin = sMin >= sMax;
        Log($"terça: seção {sec.Count} vértices, Y {y0:0.#}..{y1:0.#}, Z {z0:0.#}..{z1:0.#}, aresta Y- {sMin:0.#} / Y+ {sMax:0.#}");
        return atMin ? (y0, -1, z0, z1) : (y1, 1, z0, z1);
    }

    /// <summary>
    /// Banzo: X (ao longo da terça) e Z (mundo) das faces da seção, no plano da chapa ("at" = ponto no plano da alma da
    /// terça). A seção vem no início do banzo; cada vértice é levado ao longo do banzo até a posição horizontal de "at",
    /// senão um banzo inclinado (pontas da tesoura) deixa a chapa no Z do início dele, solta no ar.
    /// </summary>
    private (double xMin, double xMax, double zMin, double zMax) MeasureChord(Beam chord, V3 at)
    {
        using ProfileType prof = chord.GetProfType();
        AsMatrix m = chord.GetMatProfToWCS();
        V3 cd = V(chord.GetPointAtEnd()) - V(chord.GetPointAtStart());
        var cdh = new V3(cd.X, cd.Y, 0);
        double cdh2 = V3.Dot(cdh, cdh);
        double xl = double.MaxValue, xh = double.MinValue, zl = double.MaxValue, zh = double.MinValue;
        void Add(V3 q)
        {
            if (cdh2 > 1e-9) q = q + cd * (V3.Dot(new V3(at.X - q.X, at.Y - q.Y, 0), cdh) / cdh2);
            double x = V3.Dot(q - _o, _x); xl = Math.Min(xl, x); xh = Math.Max(xh, x); zl = Math.Min(zl, q.Z); zh = Math.Max(zh, q.Z);
        }
        if (prof.GetOuterAugPolygon(false, 0.1, false, out Autodesk.AdvanceSteel.Geometry.Polyline3d poly) && poly != null)
        {
            poly.GetApproxVertices(out AsPoint[] verts);
            foreach (AsPoint v in verts) Add(V(v.TransformBy(m)));
        }
        else
        {
            prof.GetGeomExtents(out AsPoint min, out AsPoint max);
            foreach (double y in new[] { min.y, max.y })
                foreach (double x in new[] { min.x, max.x }) Add(V(new AsPoint(x, y, 0).TransformBy(m)));
        }
        Log($"banzo: X {xl:0.#}..{xh:0.#}, Z {zl:0.#}..{zh:0.#} (no cruzamento com a terça)");
        return (xl, xh, zl, zh);
    }

    private List<(double y, double z)> Section(Beam beam)
    {
        using ProfileType prof = beam.GetProfType();
        AsMatrix m = beam.GetMatProfToWCS();
        if (prof.GetOuterAugPolygon(false, 0.1, false, out Autodesk.AdvanceSteel.Geometry.Polyline3d poly) && poly != null)
        {
            poly.GetApproxVertices(out AsPoint[] verts);
            if (verts.Length >= 3)
                return verts.Select(v => { V3 q = V(v.TransformBy(m)) - _o; return (V3.Dot(q, _y), V3.Dot(q, _z)); }).ToList();
        }
        prof.GetGeomExtents(out AsPoint min, out AsPoint max);
        var list = new List<(double, double)>();
        foreach (double y in new[] { min.y, max.y })
            foreach (double x in new[] { min.x, max.x })
            {
                V3 q = V(new AsPoint(x, y, 0).TransformBy(m)) - _o;
                list.Add((V3.Dot(q, _y), V3.Dot(q, _z)));
            }
        return list;
    }

    /// <summary>Abas da cantoneira do catálogo (viga provisória, fora do desenho). isAngle = a seção é uma L.</summary>
    private static AngleSize MeasureAngle(string profile, out bool isAngle)
    {
        isAngle = false;
        try
        {
            using var tmp = new StraightBeam(profile, new AsPoint(0, 0, 0), new AsPoint(100, 0, 0), new AsVector(0, 0, 1));
            using ProfileType prof = tmp.GetProfType();
            if (prof.GetOuterAugPolygon(false, 0.1, false, out Autodesk.AdvanceSteel.Geometry.Polyline3d poly) && poly != null)
            {
                poly.GetApproxVertices(out AsPoint[] v);
                double y0 = v.Min(q => q.x), y1 = v.Max(q => q.x), z0 = v.Min(q => q.y), z1 = v.Max(q => q.y);
                var inner = v.Where(q => q.x > y0 + 0.5 && q.x < y1 - 0.5 && q.y > z0 + 0.5 && q.y < z1 - 0.5).ToList();
                if (inner.Count == 1)
                {
                    isAngle = true;
                    double ty = Math.Min(inner[0].x - y0, y1 - inner[0].x), tz = Math.Min(inner[0].y - z0, z1 - inner[0].y);
                    return new AngleSize(y1 - y0, z1 - z0, Math.Min(ty, tz));
                }
            }
        }
        catch (Exception ex) { Log($"perfil {profile}: não deu para medir ({ex.Message})"); }
        return new AngleSize(0, 0, 0);
    }

    private bool Create(KneeResult res, Dictionary<int, (V3 o, V3 u, V3 v, V3 w)> frames, Beam purlin, Beam chord, bool isAngle,
        List<CreatedObjectInformation> created)
    {
        bool ok = true;
        var made = new Dictionary<(int side, string what), FilerObject>();
        foreach (KneePart part in res.Parts.Where(x => x.Kind is KneePartKind.Brace or KneePartKind.Plate))
        {
            var f = frames[part.Side];
            try
            {
                FilerObject o = part.Kind == KneePartKind.Brace ? MakeBrace(part, f, isAngle) : MakePlate(part, f);
                made[(part.Side, part.Kind == KneePartKind.Brace ? "brace" : "plate")] = o;
                created.Add(Info(o, part.Id));
            }
            catch (Exception ex) { ok = false; Log($"{part.Id} não criado: {ex.Message}"); }
        }

        var location = _p.WeldsInShop ? AtomicElement.eAssemblyLocation.kInShop : AtomicElement.eAssemblyLocation.kOnSite;
        foreach (KneePart part in res.Parts.Where(x => x.Kind is KneePartKind.Bolt or KneePartKind.Weld))
        {
            var f = frames[part.Side];
            var objs = new List<FilerObject>();
            foreach (string c in part.Connects)
            {
                if (c == "purlin") objs.Add(purlin);
                else if (c == "chord") objs.Add(chord);
                else if (made.TryGetValue((part.Side, c), out FilerObject? o)) objs.Add(o);
            }
            if (objs.Count < 2) continue;
            try
            {
                if (part.Kind == KneePartKind.Weld) created.Add(Info(MakeWeld(part, f, objs.ToArray(), location), part.Id));
                else
                    for (int k = 0; k < Math.Max(1, part.Count); k++)
                    {
                        double off = (k - (part.Count - 1) / 2.0) * part.Spacing;
                        created.Add(Info(MakeBolt(part, f, part.Origin + part.Across * off, objs.ToArray()), k == 0 ? part.Id : $"{part.Id}_{k}"));
                    }
            }
            catch (Exception ex) { Log($"{part.Id} não criado: {ex.Message}"); }
        }
        // Peças na layer da terça (sem isso ficam na layer corrente do desenho).
        foreach (CreatedObjectInformation ci in created)
            try { if (purlin.Layer.Length > 0) ci.CreatedObject.Layer = purlin.Layer; } catch (Exception) { }
        Log($"criados: {created.Count}");
        return ok;
    }

    /// <summary>JointTransferId com a assinatura dos parâmetros (ver <see cref="JointSignature"/>).</summary>
    private CreatedObjectInformation Info(FilerObject o, string id) => new()
    {
        CreatedObject = o,
        JointTransferId = JointSignature.Id(id, ParamSignature()),
        Attributes = Array.Empty<eObjectsAttribute>(),
    };

    private string? _sig;
    private string ParamSignature() => _sig ??= JointSignature.Of(_p.ToJson());

    private static V3 ToW((V3 o, V3 u, V3 v, V3 w) f, V3 l) => f.o + f.u * l.X + f.v * l.Y + f.w * l.Z;
    private static V3 DirW((V3 o, V3 u, V3 v, V3 w) f, V3 l) => f.u * l.X + f.v * l.Y + f.w * l.Z;

    /// <summary>
    /// Cantoneira: quina externa na linha HeelStart→HeelEnd, aba A encostada no plano da alma, aba B para fora. Testa a
    /// orientação com vigas provisórias e cria já na posição final (o recálculo dá sempre o mesmo resultado).
    /// Outro perfil: eixo na linha de furos, com a face de baixo encostada no plano da alma (eixo de referência embaixo).
    /// </summary>
    private FilerObject MakeBrace(KneePart part, (V3 o, V3 u, V3 v, V3 w) f, bool isAngle)
    {
        if (!isAngle) return MakeFlatBackBrace(part, f);
        V3 s = ToW(f, part.HeelStart), e = ToW(f, part.HeelEnd), a = DirW(f, part.LegA).Unit, b = DirW(f, part.LegB).Unit;
        foreach (V3 ov in new[] { a, b, a * -1, b * -1 })
        {
            List<(double u, double v)> sec = Probe(part.Profile, s, e, ov, a, b);
            if (sec.Count < 3) break;
            if (!FitsL(sec, out double u0, out double v0)) continue;
            V3 shift = a * -u0 + b * -v0;
            var placed = new StraightBeam(part.Profile, P(s + shift), P(e + shift), Vec(ov));
            placed.WriteToDb();
            if (part.Material.Length > 0) placed.Material = part.Material;
            placed.Role = part.Role;
            Log($"{part.Id}: orientação {ov}, deslocada {-u0:0.#} / {-v0:0.#}");
            return placed;
        }
        Log($"{part.Id}: não achei a orientação da cantoneira; criada sem ajuste");
        var fallback = new StraightBeam(part.Profile, P(s), P(e), Vec(b));
        fallback.WriteToDb();
        if (part.Material.Length > 0) fallback.Material = part.Material;
        fallback.Role = part.Role;
        return fallback;
    }

    /// <summary>
    /// Perfil que não é cantoneira (U dobrado, tubo...): a face plana de trás (alma do U) encosta no plano da alma da
    /// terça e da chapa (W = 0), com o resto da seção para fora (+W) e a linha de furos no meio dessa face.
    /// Testa as 4 orientações com vigas provisórias e cria já na posição final.
    /// </summary>
    private FilerObject MakeFlatBackBrace(KneePart part, (V3 o, V3 u, V3 v, V3 w) f)
    {
        V3 s = ToW(f, part.Start), e = ToW(f, part.End);
        V3 axis = (e - s).Unit, wv = f.w.Unit, av = V3.Cross(wv, axis).Unit;
        V3? bestOv = null; double bestDepth = double.MaxValue, bestA = 0, bestB = 0;
        foreach (V3 ov in new[] { av, av * -1, wv, wv * -1 })
        {
            List<(double u, double v)> sec = Probe(part.Profile, s, e, ov, av, wv);
            if (sec.Count < 3) continue;
            double a0 = sec.Min(q => q.u), a1 = sec.Max(q => q.u), b0 = sec.Min(q => q.v), b1 = sec.Max(q => q.v);
            var back = sec.Where(q => Math.Abs(q.v - b0) < 0.5).ToList();
            bool flat = back.Count >= 2 && back.Max(q => q.u) - back.Min(q => q.u) >= 0.9 * (a1 - a0);
            if (!flat || b1 - b0 >= bestDepth) continue;
            bestOv = ov; bestDepth = b1 - b0; bestA = (a0 + a1) / 2; bestB = b0;
        }
        if (bestOv is not V3 orient)
        {
            Log($"{part.Id}: perfil {part.Profile} sem face plana; criado com a altura para fora");
            orient = wv; bestA = 0; bestB = 0;
        }
        V3 shift = av * -bestA + wv * -bestB;
        var beam = new StraightBeam(part.Profile, P(s + shift), P(e + shift), Vec(orient));
        beam.WriteToDb();
        if (part.Material.Length > 0) beam.Material = part.Material;
        beam.Role = part.Role;
        Log($"{part.Id}: perfil com costa plana, orientação {orient}, profundidade {bestDepth:0.#}");
        return beam;
    }

    private List<(double u, double v)> Probe(string profile, V3 s, V3 e, V3 ov, V3 a, V3 b)
    {
        try
        {
            using var probe = new StraightBeam(profile, P(s), P(e), Vec(ov));
            var sec = SectionUV(probe, s, a, b);
            if (sec.Count >= 3) return sec;
        }
        catch (Exception) { }
        try
        {
            var probe = new StraightBeam(profile, P(s), P(e), Vec(ov));
            probe.WriteToDb();
            var sec = SectionUV(probe, s, a, b);
            DatabaseManager.Erase(new[] { probe.Handle });
            return sec;
        }
        catch (Exception ex) { Log($"viga provisória falhou: {ex.Message}"); return new(); }
    }

    private static bool FitsL(List<(double u, double v)> sec, out double u0, out double v0)
    {
        u0 = sec.Min(q => q.u); v0 = sec.Min(q => q.v);
        double u1 = sec.Max(q => q.u), v1 = sec.Max(q => q.v), mu = u0, mv = v0;
        var inner = sec.Where(q => q.u > mu + 0.5 && q.u < u1 - 0.5 && q.v > mv + 0.5 && q.v < v1 - 0.5).ToList();
        return inner.Count == 1 && inner[0].u - u0 < u1 - inner[0].u && inner[0].v - v0 < v1 - inner[0].v;
    }

    private static List<(double u, double v)> SectionUV(Beam beam, V3 origin, V3 a, V3 b)
    {
        using ProfileType prof = beam.GetProfType();
        if (!prof.GetOuterAugPolygon(false, 0.1, false, out Autodesk.AdvanceSteel.Geometry.Polyline3d poly) || poly == null) return new();
        poly.GetApproxVertices(out AsPoint[] verts);
        AsMatrix m = beam.GetMatProfToWCS();
        return verts.Select(v => { V3 q = V(v.TransformBy(m)) - origin; return (V3.Dot(q, a), V3.Dot(q, b)); }).ToList();
    }

    /// <summary>Chapa no plano da face externa da alma, com a espessura para dentro (para -W).</summary>
    private FilerObject MakePlate(KneePart part, (V3 o, V3 u, V3 v, V3 w) f)
    {
        AsPoint[] pts = part.Polygon.Select(q => P(ToW(f, q))).ToArray();
        V3 normal = f.w * -1;
        var plane = new AsPlane(pts[0], Vec(normal));
        var plate = new Plate(plane, pts, part.Thickness);
        plate.WriteToDb();
        plate.Portioning = 1;
        if (part.Material.Length > 0) plate.Material = part.Material;
        plate.Role = part.Role;
        return plate;
    }

    private FilerObject MakeBolt(KneePart part, (V3 o, V3 u, V3 v, V3 w) f, V3 at, FilerObject[] objs)
    {
        V3 ax = DirW(f, part.Axis).Unit, u = DirW(f, part.Across).Unit;
        V3 w = V3.Cross(ax, u).Unit;
        var bolt = new FinitRectScrewBoltPattern(P(ToW(f, at)), P(ToW(f, at)), Vec(u), Vec(w));
        bolt.Nx = 1; bolt.Ny = 1;
        bool plate = part.BoltGroup == 1;
        string std = plate ? _p.PlateBoltStandard : _p.PurlinBoltStandard, grade = plate ? _p.PlateBoltGrade : _p.PurlinBoltGrade,
            set = plate ? _p.PlateBoltSet : _p.PurlinBoltSet;
        if (std.Length > 0) bolt.Standard = std;
        if (grade.Length > 0) bolt.Grade = grade;
        if (set.Length > 0) bolt.BoltAssembly = set;
        bolt.ScrewDiameter = plate ? _p.PlateBoltDiameter : _p.PurlinBoltDiameter;
        bolt.WriteToDb();
        try { bolt.HoleTolerance = part.Tolerance; } catch (Exception) { }
        bolt.Connect(objs, AtomicElement.eAssemblyLocation.kOnSite);
        return bolt;
    }

    private FilerObject MakeWeld(KneePart part, (V3 o, V3 u, V3 v, V3 w) f, FilerObject[] objs, AtomicElement.eAssemblyLocation location)
    {
        V3 x = DirW(f, part.Axis).Unit;
        V3 y = f.u.Unit;
        var weld = new WeldPoint(P(ToW(f, part.Origin)), Vec(x), Vec(y));
        weld.WriteToDb();
        weld.Thickness = part.Size;
        weld.Connect(objs, location);
        return weld;
    }

    internal static void Log(string msg)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PASB");
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "mao-francesa.log");
            if (File.Exists(f) && new FileInfo(f).Length > 1_000_000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine);
        }
        catch (Exception) { }
    }

    private static AsPoint P(V3 w) => new(w.X, w.Y, w.Z);
    private static AsVector Vec(V3 w) => new(w.X, w.Y, w.Z);
    private static V3 V(AsPoint p) => new(p.x, p.y, p.z);
}
