using System;

namespace Pasb.Joints;

/// <summary>
/// Cancelamento do Query (ESC ou clique vazio). O IRule.Query não tem retorno: se ele só "voltar", o comando
/// "Criar uma junta em um grupo de juntas" (ASTORTRANSFERCONSASSUBORDINATE) chama o Query de novo na hora, sem fim,
/// e o ESC não sai do comando. Lançar uma exceção é o jeito do .NET de devolver erro ao Advance Steel, como as
/// ligações nativas (COM) fazem com o código de retorno, e encerra o comando.
/// </summary>
internal sealed class QueryCancelledException : OperationCanceledException
{
    public QueryCancelledException(string where) : base("PASB: ligação cancelada (" + where + ").") { }
}
