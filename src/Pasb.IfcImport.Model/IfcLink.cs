using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pasb.IfcImport.Model;

// IFC vinculado (docs/IFC-LINK.md): dados do vínculo e regras puras, sem AutoCAD, para testar fora do programa.

/// <summary>Contas com matrizes 4×4 no formato da xBIM (linhas, translação na última linha).</summary>
public static class PlacementMath
{
    /// <summary>Aplica <paramref name="a"/> e depois <paramref name="b"/>.</summary>
    public static double[] Multiply(double[] a, double[] b)
    {
        var r = new double[16];
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                for (int k = 0; k < 4; k++) r[4 * i + j] += a[4 * i + k] * b[4 * k + j];
        return r;
    }

    /// <summary>Inversa de uma matriz rígida (rotação + translação).</summary>
    public static double[] InverseRigid(double[] m)
    {
        double tx = m[12], ty = m[13], tz = m[14];
        return new[]
        {
            m[0], m[4], m[8], 0,
            m[1], m[5], m[9], 0,
            m[2], m[6], m[10], 0,
            -(tx * m[0] + ty * m[1] + tz * m[2]), -(tx * m[4] + ty * m[5] + tz * m[6]), -(tx * m[8] + ty * m[9] + tz * m[10]), 1,
        };
    }

    /// <summary>Eixos de um IfcAxis2Placement3D: Z é mantido e X é projetado no plano perpendicular a Z.</summary>
    public static double[] FromAxes(double ox, double oy, double oz, double[] xDir, double[] zDir)
    {
        double[] z = Unit(zDir);
        double d = xDir[0] * z[0] + xDir[1] * z[1] + xDir[2] * z[2];
        double[] x = Unit(new[] { xDir[0] - d * z[0], xDir[1] - d * z[1], xDir[2] - d * z[2] });
        double[] y = { z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0] };
        return new[] { x[0], x[1], x[2], 0, y[0], y[1], y[2], 0, z[0], z[1], z[2], 0, ox, oy, oz, 1 };
    }

    private static double[] Unit(double[] v)
    {
        double l = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        return l < 1e-12 ? new double[] { 1, 0, 0 } : new[] { v[0] / l, v[1] / l, v[2] / l };
    }
}

/// <summary>Versão de um arquivo: tamanho, data e conteúdo (SHA-256).</summary>
public sealed class FileStamp
{
    public long Size { get; set; }
    public DateTime WriteUtc { get; set; }
    public string Hash { get; set; } = "";

    public bool SameStat(FileStamp? o) => o != null && Size == o.Size && WriteUtc == o.WriteUtc;

    /// <summary>Tamanho e data, sem ler o conteúdo; nulo se o arquivo não existe ou a pasta está fora do ar.</summary>
    public static FileStamp? Stat(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? new FileStamp { Size = f.Length, WriteUtc = f.LastWriteTimeUtc } : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>
    /// Tamanho, data e hash. Nulo se o arquivo não existe, ainda está sendo gravado (aberto para escrita por outro programa)
    /// ou mudou durante a leitura.
    /// </summary>
    public static FileStamp? Read(string path)
    {
        FileStamp? before = Stat(path);
        if (before == null) return null;
        try
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
                before.Hash = System.Convert.ToHexString(SHA256.HashData(fs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return before.SameStat(Stat(path)) ? before : null;
    }
}

/// <summary>Como as coordenadas do IFC viram coordenadas do desenho. A Xref fica sempre em 0,0,0.</summary>
public enum LinkOrigin
{
    /// <summary>A origem 0,0,0 do próprio IFC (padrão; equivale a "origem para origem" do Revit).</summary>
    IfcOrigin,
    /// <summary>O local (IfcSite) do IFC, para arquivos em coordenadas UTM. A posição fica fixada no primeiro vínculo.</summary>
    Site,
    /// <summary>A georreferência da exportação IFC do desenho: o IFC cai no lugar em coordenadas de obra. Fixada no primeiro vínculo.</summary>
    Georeference,
}

/// <summary>Um IFC vinculado ao desenho. Gravado em JSON no dicionário PASB_IFC_LINKS do DWG.</summary>
public sealed class IfcLink
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Caminho do IFC como foi escolhido.</summary>
    public string IfcPath { get; set; } = "";
    /// <summary>Caminho relativo à pasta do desenho, para o projeto continuar funcionando em outro computador; vazio em outra unidade.</summary>
    public string IfcRelative { get; set; } = "";
    /// <summary>DWG gerado, relativo à pasta do desenho.</summary>
    public string DwgRelative { get; set; } = "";
    /// <summary>Nome da referência (Xref) no desenho.</summary>
    public string XrefName { get; set; } = "";
    /// <summary>Handle da definição da Xref: continua válido se o usuário renomear a referência.</summary>
    public string XrefHandle { get; set; } = "";
    /// <summary>Versão do IFC desenhada hoje.</summary>
    public FileStamp? Stamp { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public LinkOrigin Origin { get; set; }
    /// <summary>Matriz fixa IFC → desenho, em metros (nula = identidade). Não é recalculada nas atualizações.</summary>
    public double[]? Base { get; set; }
    /// <summary>Opções da importação (ImportSettings) em JSON.</summary>
    public JsonElement? Options { get; set; }
    /// <summary>Amostra de peças (GlobalId → posição em metros) da versão atual, para perceber se a origem do IFC mudou.</summary>
    public Dictionary<string, double[]> Anchors { get; set; } = new();

    /// <summary>Níveis e tipos que o arquivo contém, para a janela Mostrar/ocultar (nulo em vínculos anteriores à 0.20).</summary>
    public LinkContents? Contents { get; set; }
    /// <summary>Níveis (pelo nome) e tipos IFC ocultos. Guardar o que está oculto faz um nível ou tipo novo aparecer na atualização.</summary>
    public List<string> HiddenStoreys { get; set; } = new();
    public List<string> HiddenTypes { get; set; } = new();

    public bool HasHidden => HiddenStoreys.Count + HiddenTypes.Count > 0;
    /// <summary>A peça aparece se nem o nível nem o tipo dela estiverem ocultos.</summary>
    public bool Shows(string storeyName, string ifcType) =>
        !HiddenTypes.Contains(ifcType, StringComparer.Ordinal) && !HiddenStoreys.Contains(storeyName, StringComparer.OrdinalIgnoreCase);

    public string DisplayName => Path.GetFileName(IfcPath);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static IfcLink FromJson(string s) => JsonSerializer.Deserialize<IfcLink>(s, Json) ?? throw new InvalidDataException("Vínculo vazio.");
}

/// <summary>Resumo do que um IFC vinculado contém. Cotas em metros.</summary>
public sealed class LinkContents
{
    public const string NoStoreyName = "Sem nível";
    public List<ScanStorey> Storeys { get; set; } = new();
    public List<ScanType> Types { get; set; } = new();

    /// <summary>Níveis na ordem do arquivo (os de mesmo nome contam juntos), só os que têm peças.</summary>
    public static LinkContents From(IEnumerable<(string storey, string type)> pieces, IEnumerable<ScanStorey> order)
    {
        var storeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (s, t) in pieces) { storeys[s] = storeys.GetValueOrDefault(s) + 1; types[t] = types.GetValueOrDefault(t) + 1; }
        var c = new LinkContents { Types = types.Select(t => new ScanType { Name = t.Key, Count = t.Value }).ToList() };
        foreach (ScanStorey s in order)
            if (storeys.Remove(s.Name, out int n)) c.Storeys.Add(new ScanStorey { Key = s.Name, Name = s.Name, Elevation = s.Elevation, Count = n });
        foreach (var (name, n) in storeys.OrderBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase)) c.Storeys.Add(new ScanStorey { Key = name, Name = name, Count = n });
        return c;
    }

    public static LinkContents From(MeshPackage p)
    {
        var names = p.Storeys.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First().Name);
        // Uma peça pode ter várias geometrias: conta uma vez.
        return From(p.Instances.GroupBy(i => string.IsNullOrEmpty(i.GlobalId) ? (object)i : i.GlobalId)
            .Select(g => (names.GetValueOrDefault(g.First().StoreyKey, NoStoreyName), g.First().IfcType)), p.Storeys);
    }
}

public enum LinkState { UpToDate, Outdated, Missing, Checking }

public static class LinkRules
{
    /// <summary>Distância da origem (m) a partir da qual o modelo fica impraticável no desenho (o Revit usa ~16 km).</summary>
    public const double FarMetres = 16_000;
    private const double ShiftTolerance = 0.005;

    /// <summary>Onde está o IFC: caminho original ou, se ele não existir, o relativo ao desenho.</summary>
    public static string ResolveIfc(IfcLink l, string drawingFolder, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (l.IfcRelative.Length > 0)
        {
            string p = Path.GetFullPath(Path.Combine(drawingFolder, l.IfcRelative));
            // Desenho e IFC copiados juntos para outra pasta: vale o IFC que acompanha o desenho.
            if (exists(p)) return p;
        }
        return l.IfcPath;
    }

    public static string Relative(string drawingFolder, string file)
    {
        string r = Path.GetRelativePath(drawingFolder, file);
        return Path.IsPathRooted(r) ? "" : r;
    }

    /// <summary>Nome livre a partir de <paramref name="wanted"/>: nome, nome_2, nome_3...</summary>
    public static string Unique(string wanted, Func<string, bool> taken)
    {
        if (!taken(wanted)) return wanted;
        for (int k = 2; ; k++) if (!taken(wanted + "_" + k)) return wanted + "_" + k;
    }

    /// <summary>Compara o arquivo com a versão desenhada. A data pode mudar sem o conteúdo mudar: nesse caso não há o que atualizar.</summary>
    public static LinkState Compare(FileStamp? linked, FileStamp? now) =>
        now == null ? LinkState.Missing
        : linked == null ? LinkState.Outdated
        : linked.SameStat(now) ? LinkState.UpToDate
        : now.Hash.Length == 0 ? LinkState.Checking
        : string.Equals(now.Hash, linked.Hash, StringComparison.OrdinalIgnoreCase) ? LinkState.UpToDate : LinkState.Outdated;

    /// <summary>Distância horizontal da origem até a peça mais próxima dela (m), já com a matriz do vínculo.</summary>
    public static double DistanceFromOrigin(MeshPackage p, double[]? baseTransform)
    {
        double best = double.MaxValue;
        var first = p.Geometries.Where(g => g.VertexCount > 0).ToDictionary(g => g.Id);
        foreach (MeshInstance i in p.Instances)
        {
            if (!first.TryGetValue(i.GeometryId, out MeshGeometry? g)) continue;
            var (x, y, _) = Position(i, g, baseTransform);
            best = Math.Min(best, Math.Sqrt(x * x + y * y));
        }
        return best == double.MaxValue ? 0 : best;
    }

    /// <summary>
    /// Matriz fixa de um vínculo novo com origem no local (IfcSite). Os IFCs do mesmo projeto precisam da mesma matriz para
    /// continuar encaixados: vale a de um vínculo existente (<paramref name="shared"/>), se ela trouxer este arquivo para perto.
    /// </summary>
    public static double[]? SiteBase(MeshPackage p, double[]? shared)
    {
        if (shared != null && DistanceFromOrigin(p, shared) < FarMetres) return shared;
        return p.SiteTransform == null ? null : PlacementMath.InverseRigid(p.SiteTransform);
    }

    private static (double x, double y, double z) Position(MeshInstance i, MeshGeometry g, double[]? b)
    {
        var p = MeshPackage.Apply(i.Transform, g.Vertices[0], g.Vertices[1], g.Vertices[2]);
        return b == null ? p : MeshPackage.Apply(b, p.x, p.y, p.z);
    }

    /// <summary>Até <paramref name="max"/> peças espalhadas pelo arquivo, com a posição de cada uma.</summary>
    public static Dictionary<string, double[]> TakeAnchors(MeshPackage p, double[]? baseTransform, int max = 60)
    {
        var all = Positions(p, baseTransform);
        // Ordem pelo GlobalId: a amostra tende a ser a mesma entre revisões.
        var keys = all.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        double step = Math.Max(1.0, keys.Count / (double)max);
        var r = new Dictionary<string, double[]>(StringComparer.Ordinal);
        for (double k = 0; k < keys.Count && r.Count < max; k += step) r[keys[(int)k]] = all[keys[(int)k]].Select(v => Math.Round(v, 4)).ToArray();
        return r;
    }

    private static Dictionary<string, double[]> Positions(MeshPackage p, double[]? baseTransform)
    {
        var geoms = p.Geometries.Where(g => g.VertexCount > 0).ToDictionary(g => g.Id);
        var r = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (MeshInstance i in p.Instances)
        {
            if (string.IsNullOrEmpty(i.GlobalId) || r.ContainsKey(i.GlobalId) || !geoms.ContainsKey(i.GeometryId)) continue;
            // A origem da peça, e não um vértice: editar o corpo da peça não conta como deslocamento.
            var q = baseTransform == null ? (i.Transform[12], i.Transform[13], i.Transform[14])
                                          : MeshPackage.Apply(baseTransform, i.Transform[12], i.Transform[13], i.Transform[14]);
            r[i.GlobalId] = new[] { q.Item1, q.Item2, q.Item3 };
        }
        return r;
    }

    /// <summary>
    /// Deslocamento do arquivo inteiro entre duas revisões (m), ou nulo. Só acusa quando a maioria das peças conhecidas
    /// andou, sinal de que a origem da exportação mudou, e não de que o projetista moveu algumas peças.
    /// </summary>
    public static double? WholeModelShift(IReadOnlyDictionary<string, double[]> before, MeshPackage now, double[]? baseTransform)
    {
        var pos = Positions(now, baseTransform);
        var moves = new List<double>();
        foreach (var (id, a) in before)
            if (pos.TryGetValue(id, out double[]? b))
                moves.Add(Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2])));
        if (moves.Count < 3) return null;
        moves.Sort();
        return moves.Count(m => m > ShiftTolerance) >= 0.8 * moves.Count ? moves[moves.Count / 2] : null;
    }
}
