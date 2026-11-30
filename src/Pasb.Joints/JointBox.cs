using System;
using Autodesk.AdvanceSteel.CADAccess;
using AcDb = Autodesk.AutoCAD.DatabaseServices;
using AsId = Autodesk.AdvanceSteel.CADLink.Database.ObjectId;

namespace Pasb.Joints;

/// <summary>
/// Caixa cinza da ligação (entidade AstUserDialogConObjRepr do AutoCAD). É nela que se dá o duplo clique para abrir a
/// janela de parâmetros. O Advance Steel a cria no layer CORRENTE: se ele estiver desligado ou travado, a caixa some
/// e não dá para editar a ligação (o clique pega a peça e abre só as propriedades dela). Aqui a caixa vai para o layer
/// das peças da ligação.
/// </summary>
internal static class JointBox
{
    private const string ReprClass = "AstUserDialogConObjRepr";

    /// <summary>Põe a caixa da ligação no layer pedido. Retorna o que fez (para o log). Nunca lança.</summary>
    public static string MoveToLayer(AsId jointId, string layer)
    {
        try
        {
            if (string.IsNullOrEmpty(layer)) return "caixa: sem layer de destino";
            FilerObject? joint = DatabaseManager.Open(jointId);
            if (joint == null) return "caixa: ligação não abriu";
            long jh = Convert.ToInt64(joint.Handle, 16);
            AcDb.Database db = AcDb.HostApplicationServices.WorkingDatabase;
            // A caixa é criada logo depois da ligação (handle seguinte); confere que ela aponta para esta ligação.
            for (long k = 1; k <= 16; k++)
            {
                if (!db.TryGetObjectId(new AcDb.Handle(jh + k), out AcDb.ObjectId id) || id.IsNull || id.IsErased) continue;
                if (!string.Equals(id.ObjectClass.Name, ReprClass, StringComparison.OrdinalIgnoreCase)) continue;
                AsId? owner = null;
                try { owner = DatabaseManager.GetFilerObjectId(new AsId(id.OldIdPtr)); } catch (Exception) { }
                if (owner == null || owner.IsNull() || DatabaseManager.Open(owner)?.Handle != joint.Handle) continue;

                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                var lt = (AcDb.LayerTable)tr.GetObject(db.LayerTableId, AcDb.OpenMode.ForRead);
                if (!lt.Has(layer)) return $"caixa: layer {layer} não existe";
                var ent = (AcDb.Entity)tr.GetObject(id, AcDb.OpenMode.ForWrite, false, true);
                string before = ent.Layer;
                if (!string.Equals(before, layer, StringComparison.OrdinalIgnoreCase)) ent.Layer = layer;
                tr.Commit();
                return $"caixa {id.Handle}: layer {before} -> {layer}";
            }
            return "caixa: não achada";
        }
        catch (Exception ex) { return "caixa: falhou (" + ex.Message + ")"; }
    }
}
