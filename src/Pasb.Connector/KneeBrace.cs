using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pasb.Connector;

// =====================================================================================================================
// Mão francesa (escora entre a terça e o banzo inferior da tesoura).
//
// A mão francesa fica no plano da face externa da alma da terça (lateral da terça, nunca embaixo dela):
// a aba encostada da cantoneira (ou a face do perfil) parafusa na alma da terça em cima e numa chapa (gusset)
// soldada no banzo inferior embaixo. A chapa fica no mesmo plano, encostada na face lateral do banzo.
//
// Geometria no "sistema da mão francesa", um para cada lado da tesoura:
//   U = ao longo da terça, saindo da tesoura para o lado da mão francesa (U = 0 no plano da tesoura);
//   V = na altura da alma da terça, para cima (V = 0 na face de baixo da terça);
//   W = normal à alma, para fora (W = 0 na face externa da alma; a chapa fica em W < 0, a cantoneira em W > 0).
// A ligação nativa (Pasb.Joints.KneeBraceJoint) mede a terça e o banzo, chama Build e cria as peças.
// =====================================================================================================================

public enum KneeSides { Both, Positive, Negative }
public enum KneeHeel { Below, Above }

/// <summary>Parâmetros da mão francesa (abas da ligação). Medidas em mm.</summary>
public sealed class KneeBraceParams
{
    /// <summary>2 = chapa menor e 1 parafuso de cada lado por padrão (0.16.2).</summary>
    public const int CurrentSchema = 2;
    public int SchemaVersion { get; set; } = CurrentSchema;

    // 1 - Geral
    public KneeSides Sides { get; set; } = KneeSides.Both;
    /// <summary>Distância do plano da tesoura até o (primeiro) parafuso na alma da terça, ao longo da terça.</summary>
    public double PurlinBoltDistance { get; set; } = 600;
    /// <summary>Altura do parafuso na alma, a partir da face de baixo da terça (0 = meio da alma).</summary>
    public double PurlinBoltHeight { get; set; } = 0;
    /// <summary>
    /// Mão francesa e chapa num plano vertical que encosta na alma da terça na altura do parafuso. Em terça girada
    /// (perpendicular a um banzo superior inclinado) o pé cai no nó do montante, e não deslocado pela inclinação da alma.
    /// Desmarcado = no plano da alma da terça (comportamento antigo).
    /// </summary>
    public bool VerticalBrace { get; set; } = true;

    // 2 - Mão francesa
    public string BraceProfile { get; set; } = "Angle_eq DIN18800-1#@§@#L40X4";
    public string BraceMaterial { get; set; } = "ASTMA36";
    /// <summary>Furação: da quina (costas da aba saliente) até a linha de parafusos (0 = 55% da aba).</summary>
    public double BraceGauge { get; set; } = 0;
    public KneeHeel Heel { get; set; } = KneeHeel.Below;
    public double TopEndDistance { get; set; } = 25;
    public double BottomEndDistance { get; set; } = 25;

    // 3 - Chapa no banzo
    public double PlateThickness { get; set; } = 6.35;
    public string PlateMaterial { get; set; } = "ASTMA36";
    /// <summary>Medidas mínimas: crescem sozinhas se os parafusos da chapa não couberem.</summary>
    public double PlateLength { get; set; } = 120;
    public double PlateHeight { get; set; } = 90;
    /// <summary>Quanto a chapa desce abaixo do topo do banzo (0 = até a face de baixo do banzo).</summary>
    public double PlateBelowTop { get; set; } = 0;
    /// <summary>Folga entre a chapa e a face lateral do banzo.</summary>
    public double PlateGap { get; set; } = 0;
    /// <summary>Chanfro no canto de cima, do lado de fora (0 = sem chanfro).</summary>
    public double PlateChamfer { get; set; } = 30;
    /// <summary>Furo da chapa: distância da face do banzo (ao longo da terça).</summary>
    public double PlateBoltFromChord { get; set; } = 60;
    /// <summary>Furo da chapa: altura acima do topo do banzo.</summary>
    public double PlateBoltHeight { get; set; } = 45;
    public double WeldSize { get; set; } = 4;
    public bool WeldsInShop { get; set; } = true;

    // 4 - Parafusos na terça (mão francesa x alma da terça)
    public string PurlinBoltStandard { get; set; } = "14399-4";
    public string PurlinBoltGrade { get; set; } = "10.9";
    public double PurlinBoltDiameter { get; set; } = 12;
    public string PurlinBoltSet { get; set; } = "Mu2S";
    public int PurlinBoltCount { get; set; } = 1;
    public double PurlinBoltSpacing { get; set; } = 40;
    public double PurlinBoltTolerance { get; set; } = 1.5;

    // 5 - Parafusos na chapa (mão francesa x chapa do banzo)
    public string PlateBoltStandard { get; set; } = "14399-4";
    public string PlateBoltGrade { get; set; } = "10.9";
    public double PlateBoltDiameter { get; set; } = 12;
    public string PlateBoltSet { get; set; } = "Mu2S";
    public int PlateBoltCount { get; set; } = 1;
    public double PlateBoltSpacing { get; set; } = 40;
    public double PlateBoltTolerance { get; set; } = 1.5;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    /// <summary>
    /// Lê a última configuração usada. Configuração de versão antiga (sem SchemaVersion 2): volta a chapa e os
    /// parafusos para o padrão novo (chapa menor, 1 parafuso de cada lado) e mantém o resto.
    /// </summary>
    public static KneeBraceParams FromJson(string json)
    {
        KneeBraceParams p = JsonSerializer.Deserialize<KneeBraceParams>(json, Json) ?? new KneeBraceParams();
        if (p.SchemaVersion < CurrentSchema)
        {
            var d = new KneeBraceParams();
            p.PlateLength = d.PlateLength; p.PlateHeight = d.PlateHeight; p.PlateChamfer = d.PlateChamfer;
            p.PlateBoltFromChord = d.PlateBoltFromChord; p.PlateBoltHeight = d.PlateBoltHeight;
            p.PurlinBoltCount = d.PurlinBoltCount; p.PlateBoltCount = d.PlateBoltCount;
            p.SchemaVersion = CurrentSchema;
        }
        return p;
    }
}

/// <summary>
/// Medidas da terça e do banzo num lado da tesoura, no sistema da mão francesa (U, V, W).
/// PurlinHeight: altura da alma (V de 0 a PurlinHeight). ChordFace: U da face lateral do banzo voltada para a mão
/// francesa. ChordTop/ChordBottom: V do topo e da face de baixo do banzo. BraceIsAngle/BraceLeg: perfil da mão
/// francesa é cantoneira e a largura da aba encostada (para a furação automática).
/// </summary>
public readonly record struct KneeSideInput(double PurlinHeight, double ChordFace, double ChordTop, double ChordBottom, bool BraceIsAngle, double BraceLeg);

public enum KneePartKind { Brace, Plate, Bolt, Weld }

/// <summary>Peça da mão francesa no sistema (U, V, W) do seu lado.</summary>
public sealed class KneePart
{
    public KneePartKind Kind { get; init; }
    /// <summary>Identificador estável (vira o JointTransferId).</summary>
    public string Id { get; init; } = "";
    public string Role { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Material { get; init; } = "";
    /// <summary>Lado: +1 ou -1 (sentido da terça).</summary>
    public int Side { get; init; }
    /// <summary>Mão francesa: linha dos parafusos (de baixo para cima).</summary>
    public V3 Start { get; init; }
    public V3 End { get; init; }
    /// <summary>Cantoneira: linha da quina externa e direções das abas (A encostada, B saliente).</summary>
    public V3 HeelStart { get; init; }
    public V3 HeelEnd { get; init; }
    public V3 LegA { get; init; }
    public V3 LegB { get; init; }
    /// <summary>Chapa: contorno (no plano W = 0, espessura para -W).</summary>
    public V3[] Polygon { get; init; } = Array.Empty<V3>();
    public double Thickness { get; init; }
    /// <summary>Parafuso e solda: centro do grupo e eixo; parafuso: direção da fileira.</summary>
    public V3 Origin { get; init; }
    public V3 Axis { get; init; }
    public V3 Across { get; init; }
    public double Size { get; init; }
    public double Tolerance { get; init; }
    public int Count { get; init; } = 1;
    public double Spacing { get; init; }
    /// <summary>Parafusos: 0 = na terça, 1 = na chapa.</summary>
    public int BoltGroup { get; init; }
    /// <summary>Peças ligadas: "brace", "plate", "purlin", "chord".</summary>
    public string[] Connects { get; init; } = Array.Empty<string>();
}

public sealed class KneeResult
{
    public List<KneePart> Parts { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Notes { get; } = new();
}

public static class KneeBraceGeometry
{
    private static readonly V3 W = new(0, 0, 1);

    /// <summary>Lados pedidos: +1 (sentido da terça) e/ou -1.</summary>
    public static int[] SidesOf(KneeSides s) => s switch
    {
        KneeSides.Positive => new[] { 1 },
        KneeSides.Negative => new[] { -1 },
        _ => new[] { 1, -1 },
    };

    /// <summary>Monta a mão francesa de um lado. As coordenadas são do sistema (U, V, W) desse lado.</summary>
    public static void BuildSide(KneeBraceParams p, KneeSideInput m, int side, KneeResult res)
    {
        string tag = side > 0 ? "P" : "N";
        if (m.PurlinHeight <= 0) { res.Errors.Add($"lado {tag}: altura da terça inválida"); return; }
        if (m.ChordTop <= m.ChordBottom) { res.Errors.Add($"lado {tag}: banzo sem altura"); return; }
        if (m.ChordTop >= 0) { res.Errors.Add($"lado {tag}: o banzo não está abaixo da terça"); return; }

        // Parafuso de cima (na alma da terça) e de baixo (na chapa).
        double vt = p.PurlinBoltHeight > 0 ? p.PurlinBoltHeight : m.PurlinHeight / 2;
        if (vt >= m.PurlinHeight) { res.Errors.Add($"lado {tag}: parafuso acima da terça ({vt:0.#} >= {m.PurlinHeight:0.#})"); return; }
        double u0 = m.ChordFace + p.PlateGap;
        var top = new V3(p.PurlinBoltDistance, vt, 0);
        var bot = new V3(u0 + p.PlateBoltFromChord, m.ChordTop + p.PlateBoltHeight, 0);
        V3 axis = top - bot;
        if (axis.Length < 50 || axis.X <= 0 || axis.Y <= 0)
        {
            res.Errors.Add($"lado {tag}: a mão francesa não sobe da chapa para a terça (furo da chapa em U {bot.X:0.#}, V {bot.Y:0.#}; furo na terça em U {top.X:0.#})");
            return;
        }
        V3 d = axis.Unit;
        double angle = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
        if (angle < 25 || angle > 70) res.Notes.Add($"lado {tag}: mão francesa a {angle:0}° da terça (o usual é entre 30° e 60°)");

        int nt = Math.Max(1, p.PurlinBoltCount), nb = Math.Max(1, p.PlateBoltCount);
        // Parafusos de cima: o primeiro em "top", os outros descendo pela mão francesa. De baixo: o primeiro em "bot", subindo.
        V3 topCenter = top - d * ((nt - 1) * p.PurlinBoltSpacing / 2);
        V3 botCenter = bot + d * ((nb - 1) * p.PlateBoltSpacing / 2);
        if ((nt - 1) * p.PurlinBoltSpacing * d.Y > m.PurlinHeight * 0.6)
            res.Notes.Add($"lado {tag}: os {nt} parafusos na alma ocupam mais de 60% da altura da terça");
        V3 start = bot - d * p.BottomEndDistance, end = top + d * p.TopEndDistance;

        // Mão francesa: aba A encostada no plano W = 0, aba B saindo para +W. A quina fica a "gauge" da linha de furos.
        var n = new V3(d.Y, -d.X, 0);                                 // perpendicular no plano, para baixo
        if (p.Heel == KneeHeel.Above) n = n * -1;
        double gauge = p.BraceGauge > 0 ? p.BraceGauge : Math.Round((m.BraceLeg > 0 ? m.BraceLeg : 40) * 0.55, 1);
        res.Parts.Add(new KneePart
        {
            Kind = KneePartKind.Brace, Id = $"MF_{tag}", Role = "Mão francesa", Side = side,
            Profile = p.BraceProfile, Material = p.BraceMaterial,
            Start = start, End = end,
            HeelStart = start + n * gauge, HeelEnd = end + n * gauge,
            LegA = n * -1, LegB = W,
        });

        // Chapa no banzo: encostada na face lateral do banzo, do pé (abaixo do topo) até PlateHeight acima do topo.
        // Comprimento e altura são mínimos: com mais parafusos na chapa ela cresce até caber o último furo, com a
        // distância mínima à borda (1,5 x diâmetro) também no chanfro.
        double need = 1.5 * p.PlateBoltDiameter;
        V3 botLast = bot + d * ((nb - 1) * p.PlateBoltSpacing);
        double vb = p.PlateBelowTop > 0 ? m.ChordTop - p.PlateBelowTop : m.ChordBottom;
        double vTop = Math.Max(m.ChordTop + p.PlateHeight, botLast.Y + need);
        double u1 = Math.Max(u0 + p.PlateLength, botLast.X + need);
        double ch = Math.Min(Math.Max(0, p.PlateChamfer), Math.Min(u1 - u0, vTop - m.ChordTop) * 0.6);
        double chamferLack = ch > 0 ? Math.Max(bot.X + bot.Y, botLast.X + botLast.Y) + need * Math.Sqrt(2) - (u1 + vTop - ch) : 0;
        if (chamferLack > 0) vTop += chamferLack;
        if (vTop > m.ChordTop + p.PlateHeight + 1e-6 || u1 > u0 + p.PlateLength + 1e-6)
            res.Notes.Add($"lado {tag}: chapa aumentada para {u1 - u0:0} x {vTop - m.ChordTop:0} acima do banzo para caber {nb} parafuso(s)");
        var poly = new List<V3> { new(u0, vb, 0), new(u1, vb, 0) };
        if (ch > 0) { poly.Add(new V3(u1, vTop - ch, 0)); poly.Add(new V3(u1 - ch, vTop, 0)); }
        else poly.Add(new V3(u1, vTop, 0));
        poly.Add(new V3(u0, vTop, 0));
        res.Parts.Add(new KneePart
        {
            Kind = KneePartKind.Plate, Id = $"MF_{tag}_CH", Role = "Chapa da mão francesa", Side = side,
            Material = p.PlateMaterial, Thickness = p.PlateThickness, Polygon = poly.ToArray(),
        });
        double edgeU = Math.Min(bot.X - u0, u1 - botLast.X), edgeV = vTop - Math.Max(bot.Y, botLast.Y);
        if (edgeU < need || edgeV < need || bot.Y < m.ChordTop + need)
            res.Notes.Add($"lado {tag}: furo da chapa perto da borda (U {edgeU:0.#}, topo {edgeV:0.#}; mínimo {need:0.#})");
        foreach (V3 q in new[] { bot, botLast })
            if (q.X > u1 || q.X < u0 || q.Y > vTop) { res.Errors.Add($"lado {tag}: o furo da mão francesa fica fora da chapa"); break; }

        // Solda da chapa na face do banzo (ao longo da altura do banzo encostada).
        double wv0 = Math.Max(vb, m.ChordBottom), wv1 = Math.Min(vTop, m.ChordTop);
        res.Parts.Add(new KneePart
        {
            Kind = KneePartKind.Weld, Id = $"MF_{tag}_S", Role = "Solda", Side = side,
            Origin = new V3(u0, (wv0 + wv1) / 2, -p.PlateThickness / 2), Axis = new V3(0, 1, 0), Size = p.WeldSize,
            Connects = new[] { "plate", "chord" },
        });

        res.Parts.Add(new KneePart
        {
            Kind = KneePartKind.Bolt, Id = $"MF_{tag}_PT", Role = "Parafuso na terça", Side = side, BoltGroup = 0,
            Origin = topCenter, Axis = W, Across = d, Count = nt, Spacing = p.PurlinBoltSpacing, Tolerance = p.PurlinBoltTolerance,
            Connects = new[] { "brace", "purlin" },
        });
        res.Parts.Add(new KneePart
        {
            Kind = KneePartKind.Bolt, Id = $"MF_{tag}_PC", Role = "Parafuso na chapa", Side = side, BoltGroup = 1,
            Origin = botCenter, Axis = W, Across = d, Count = nb, Spacing = p.PlateBoltSpacing, Tolerance = p.PlateBoltTolerance,
            Connects = new[] { "brace", "plate" },
        });
    }
}
