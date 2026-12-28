using Autodesk.AutoCAD.DatabaseServices;
using AcDoc = Autodesk.AutoCAD.ApplicationServices.Document;

namespace Pasb.Diagnostics.AdvanceSteel;

/// <summary>
/// Confere a vista ativa do editor. Se ela apontar para um objeto apagado, a faixa de opções do AutoCAD fecha o programa
/// com ERRO FATAL e0434352h ao consultar o sol da vista (Util.IsSunStatusEnabled não trata a falha). Só lê.
/// </summary>
internal static class ActiveView
{
    internal const string Warning = "a vista ativa do desenho ficou inválida e o Advance Steel pode fechar com erro fatal. "
        + "Salve uma cópia do desenho com outro nome, feche e abra de novo antes de continuar";

    private static string _lost = "";   // desenho já avisado

    /// <summary>Descrição do problema, ou nulo se a vista está boa. Lê a vista como a faixa de opções lê. Nunca lança.</summary>
    internal static string? Problem(AcDoc doc)
    {
        try
        {
            ObjectId id = doc.Editor.ActiveViewportId;
            if (id.IsNull) return null;   // a faixa de opções também aceita
            using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
            tr.GetObject(id, OpenMode.ForRead);
            tr.Commit();
            return null;
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex) { return ex.ErrorStatus.ToString(); }
        catch (System.Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
    }

    /// <summary>Confere e registra em inicio.log a primeira etapa em que a vista se perdeu. Devolve true se está boa.</summary>
    internal static bool Check(AcDoc doc, string stage)
    {
        if (Problem(doc) is not { } p) { if (_lost == doc.Name) _lost = ""; return true; }
        if (_lost != doc.Name) { _lost = doc.Name; StartupLog.Write($"Vista ativa inválida ({p}) em: {stage}"); }
        return false;
    }
}
