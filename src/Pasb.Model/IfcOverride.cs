using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Pasb.Model;

/// <summary>
/// Classe IFC escolhida pelo usuário para uma peça (comando PASB_CLASSE_IFC, docs/CLASSE-IFC.md).
/// Fica guardada na própria peça, no XData do Advance Steel <see cref="XDataName"/>, como JSON em UTF-8,
/// e substitui a classe padrão da categoria na exportação IFC (ex.: um perfil de laje sai como IfcSlab FLOOR).
/// </summary>
/// <param name="IfcClass">Entidade IFC4, ex.: "IfcSlab". Sempre uma das chaves de <see cref="Catalog"/>.</param>
/// <param name="PredefinedType">Valor do enum PredefinedType da classe, ex.: "FLOOR".</param>
/// <param name="ObjectType">Texto livre do atributo ObjectType (ex.: "Laje 1"). Obrigatório com USERDEFINED.</param>
public sealed record IfcOverride(string IfcClass, string PredefinedType, string? ObjectType = null)
{
    /// <summary>Nome do registro XData do Advance Steel (FilerObject.setXData/getXData).</summary>
    public const string XDataName = "PASB_CLASSE_IFC";

    /// <summary>Chave no cabeçalho de cada objeto do JSON de leitura (objects.jsonl).</summary>
    public const string JsonKey = "ifcOverride";

    /// <summary>
    /// Classes IFC4 oferecidas e seus PredefinedType (IFC4 ADD2 TC1). Só entram entidades cujos atributos são exatamente
    /// GlobalId, OwnerHistory, Name, Description, ObjectType, ObjectPlacement, Representation, Tag, PredefinedType:
    /// o exportador grava todas com a mesma linha.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Catalog = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["IfcBeam"] = new[] { "BEAM", "JOIST", "HOLLOWCORE", "LINTEL", "SPANDREL", "T_BEAM", "USERDEFINED", "NOTDEFINED" },
        ["IfcColumn"] = new[] { "COLUMN", "PILASTER", "USERDEFINED", "NOTDEFINED" },
        ["IfcMember"] = new[] { "MEMBER", "BRACE", "CHORD", "COLLAR", "MULLION", "PLATE", "POST", "PURLIN", "RAFTER", "STRINGER", "STRUT", "STUD", "USERDEFINED", "NOTDEFINED" },
        ["IfcSlab"] = new[] { "FLOOR", "ROOF", "LANDING", "BASESLAB", "USERDEFINED", "NOTDEFINED" },
        ["IfcPlate"] = new[] { "SHEET", "CURTAIN_PANEL", "USERDEFINED", "NOTDEFINED" },
        ["IfcWall"] = new[] { "STANDARD", "MOVABLE", "PARAPET", "PARTITIONING", "PLUMBINGWALL", "SHEAR", "SOLIDWALL", "POLYGONAL", "ELEMENTEDWALL", "USERDEFINED", "NOTDEFINED" },
        ["IfcFooting"] = new[] { "PAD_FOOTING", "STRIP_FOOTING", "FOOTING_BEAM", "PILE_CAP", "CAISSON_FOUNDATION", "USERDEFINED", "NOTDEFINED" },
        ["IfcRailing"] = new[] { "HANDRAIL", "GUARDRAIL", "BALUSTRADE", "USERDEFINED", "NOTDEFINED" },
        ["IfcCovering"] = new[] { "CLADDING", "ROOFING", "FLOORING", "CEILING", "MOLDING", "SKIRTINGBOARD", "INSULATION", "MEMBRANE", "SLEEVING", "WRAPPING", "USERDEFINED", "NOTDEFINED" },
        ["IfcDiscreteAccessory"] = new[] { "ANCHORPLATE", "BRACKET", "SHOE", "USERDEFINED", "NOTDEFINED" },
        ["IfcBuildingElementProxy"] = new[] { "ELEMENT", "COMPLEX", "PARTIAL", "PROVISIONFORVOID", "PROVISIONFORSPACE", "USERDEFINED", "NOTDEFINED" },
    };

    /// <summary>Nome em português de cada classe, para a janela.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IfcBeam"] = "Viga", ["IfcColumn"] = "Pilar", ["IfcMember"] = "Barra (terça, diagonal, montante...)", ["IfcSlab"] = "Laje",
        ["IfcPlate"] = "Chapa", ["IfcWall"] = "Parede", ["IfcFooting"] = "Fundação", ["IfcRailing"] = "Guarda-corpo",
        ["IfcCovering"] = "Revestimento (telha, fechamento, piso)", ["IfcDiscreteAccessory"] = "Acessório (consolo, apoio)",
        ["IfcBuildingElementProxy"] = "Elemento genérico",
    };

    /// <summary>Categorias (<see cref="Categories"/>) cuja classe IFC o usuário pode trocar: peças físicas (não ligações, soldas nem objetos internos).</summary>
    public static bool Overridable(string category) => category is not ("joint" or "connection" or "joint_parameters" or "internal" or "weld");

    /// <summary>
    /// Classe e tipo com que o exportador grava a peça sem escolha do usuário (IfcExporter): perfil → IfcBeam BEAM,
    /// chapa → IfcPlate SHEET, outras peças → IfcBuildingElementProxy NOTDEFINED. Sem descrição: o ObjectType é o tipo do
    /// Advance Steel. Nulo para categorias que não podem ser trocadas (<see cref="Overridable"/>) e para parafusos/chumbadores.
    /// </summary>
    public static IfcOverride? DefaultFor(string category) => !Overridable(category) || category is "bolts" or "anchors" ? null : category switch
    {
        "beam" => new IfcOverride("IfcBeam", "BEAM"),
        "plate" => new IfcOverride("IfcPlate", "SHEET"),
        _ => new IfcOverride("IfcBuildingElementProxy", "NOTDEFINED"),
    };

    /// <summary>Erro de validação, ou nulo quando a combinação é válida para o IFC4.</summary>
    public string? Validate()
    {
        if (!Catalog.TryGetValue(IfcClass ?? "", out string[]? types)) return $"Classe IFC '{IfcClass}' não suportada.";
        if (!types.Contains(PredefinedType)) return $"Tipo '{PredefinedType}' não existe em {IfcClass}.";
        // Regra do IFC4 (CorrectPredefinedType): USERDEFINED exige ObjectType preenchido.
        if (PredefinedType == "USERDEFINED" && string.IsNullOrWhiteSpace(ObjectType)) return "Com o tipo USERDEFINED, preencha a descrição (ObjectType).";
        return null;
    }

    public JsonObject ToJson()
    {
        var j = new JsonObject { ["class"] = IfcClass, ["predefinedType"] = PredefinedType };
        if (!string.IsNullOrWhiteSpace(ObjectType)) j["objectType"] = ObjectType!.Trim();
        return j;
    }

    /// <summary>Lê o JSON; nulo se faltar campo ou a combinação for inválida (dado antigo ou corrompido não derruba a exportação).</summary>
    public static IfcOverride? FromJson(JsonNode? node)
    {
        if (node is not JsonObject j) return null;
        string? cls = (j["class"] as JsonValue)?.TryGetValue(out string? c) == true ? c : null;
        string? pt = (j["predefinedType"] as JsonValue)?.TryGetValue(out string? p) == true ? p : null;
        string? ot = (j["objectType"] as JsonValue)?.TryGetValue(out string? o) == true ? o : null;
        if (cls is null || pt is null) return null;
        var r = new IfcOverride(cls, pt, string.IsNullOrWhiteSpace(ot) ? null : ot!.Trim());
        return r.Validate() is null ? r : null;
    }

    public byte[] ToBytes() => Encoding.UTF8.GetBytes(ToJson().ToJsonString());

    public static IfcOverride? FromBytes(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try { return FromJson(JsonNode.Parse(Encoding.UTF8.GetString(data).TrimEnd('\0'))); }
        catch (Exception) { return null; }
    }

    /// <summary>Texto curto para mensagens: "IfcSlab.FLOOR (Laje 1)".</summary>
    public override string ToString() => IfcClass + "." + PredefinedType + (ObjectType is null ? "" : " (" + ObjectType + ")");
}
