using System;
using System.Security.Cryptography;
using System.Text;

namespace Pasb.Joints;

/// <summary>
/// Assinatura curta dos parâmetros de uma ligação, para entrar no JointTransferId das peças criadas.
/// Com o mesmo JointTransferId o Advance Steel mantém a peça antiga no recálculo: editar a ligação (perfil, espessura,
/// medidas...) não mudava nada. Com a assinatura, parâmetros novos dão ids novos e as peças são trocadas de verdade;
/// recalcular sem mudar parâmetros (mover uma peça de entrada) mantém os ids.
/// </summary>
internal static class JointSignature
{
    /// <summary>8 dígitos hexadecimais do SHA-1 do JSON dos parâmetros (estável entre sessões, ao contrário de GetHashCode).</summary>
    public static string Of(string paramsJson)
    {
        using var sha = SHA1.Create();
        byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(paramsJson));
        return BitConverter.ToString(h, 0, 4).Replace("-", "");
    }

    public static string Id(string baseId, string signature) => baseId + "@" + signature;
}
