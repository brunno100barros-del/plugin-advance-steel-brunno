using System;
using System.Collections.Generic;
using System.Linq;

namespace Pasb.Model;

/// <summary>
/// Um campo da janela "Classe IFC" para várias peças: um valor comum, ou "VAR" (as peças têm valores diferentes).
/// Ao aplicar, um campo VAR mantém o valor de cada peça.
/// </summary>
public readonly record struct IfcField(string? Value, bool Varies)
{
    /// <summary>Texto mostrado na janela quando as peças têm valores diferentes.</summary>
    public const string VarText = "VAR";

    public static readonly IfcField Var = new(null, true);
    public static IfcField Of(string? value) => new(value, false);

    /// <summary>Valor comum, ou VAR se houver mais de um valor distinto (nulo conta como valor: descrição vazia).</summary>
    public static IfcField Merge(IEnumerable<string?> values)
    {
        var distinct = values.Distinct(StringComparer.Ordinal).Take(2).ToList();
        return distinct.Count == 1 ? Of(distinct[0]) : distinct.Count == 0 ? Of(null) : Var;
    }

    public override string ToString() => Varies ? VarText : Value ?? "";
}

/// <summary>Uma peça selecionada: classe gravada pelo PASB (ou nenhuma) e a classe que o exportador usa sem ela.</summary>
/// <param name="Stored">XData PASB_CLASSE_IFC da peça; nulo = sem escolha (padrão).</param>
/// <param name="Default">Classe padrão do exportador para a categoria da peça (<see cref="IfcOverride.DefaultFor"/>).</param>
public sealed record IfcClassPart(IfcOverride? Stored, IfcOverride Default)
{
    /// <summary>Classe com que a peça sai hoje na exportação.</summary>
    public IfcOverride Effective => Stored ?? Default;
}

/// <summary>
/// O que a janela "Classe IFC" pede para as peças selecionadas: cada campo é um valor ou VAR (manter o de cada peça).
/// </summary>
public sealed record IfcClassEdit(IfcField IfcClass, IfcField PredefinedType, IfcField ObjectType)
{
    /// <summary>Valores atuais da seleção: o comum de cada campo, ou VAR.</summary>
    public static IfcClassEdit FromParts(IReadOnlyCollection<IfcClassPart> parts) => new(
        IfcField.Merge(parts.Select(p => (string?)p.Effective.IfcClass)),
        IfcField.Merge(parts.Select(p => (string?)p.Effective.PredefinedType)),
        IfcField.Merge(parts.Select(p => p.Effective.ObjectType)));

    /// <summary>Classe que a peça passa a ter: campos VAR mantêm o valor dela.</summary>
    public IfcOverride ApplyTo(IfcClassPart part)
    {
        IfcOverride cur = part.Effective;
        string? ot = ObjectType.Varies ? cur.ObjectType : ObjectType.Value;
        return new IfcOverride(
            IfcClass.Varies ? cur.IfcClass : IfcClass.Value ?? cur.IfcClass,
            PredefinedType.Varies ? cur.PredefinedType : PredefinedType.Value ?? cur.PredefinedType,
            string.IsNullOrWhiteSpace(ot) ? null : ot!.Trim());
    }

    /// <summary>
    /// O que gravar no XData da peça: nulo quando o resultado é igual à classe padrão sem descrição (a peça volta ao padrão
    /// e sai da lista de peças alteradas).
    /// </summary>
    public IfcOverride? StoredFor(IfcClassPart part)
    {
        IfcOverride r = ApplyTo(part);
        return r == part.Default ? null : r;
    }

    /// <summary>Erro de validação (o primeiro, com quantas peças ele afeta), ou nulo quando todas as peças ficam válidas.</summary>
    public string? Validate(IReadOnlyCollection<IfcClassPart> parts)
    {
        var errors = parts.Select(p => ApplyTo(p).Validate()).Where(e => e is not null).GroupBy(e => e!).ToList();
        if (errors.Count == 0) return null;
        var first = errors[0];
        return parts.Count == 1 ? first.Key : $"{first.Key} ({first.Count()} de {parts.Count} peça(s))";
    }
}
