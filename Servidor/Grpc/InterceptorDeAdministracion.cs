using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Servidor.Grpc;

// Solo protege el servicio Administracion: exige la metadata x-admin-token igual a ADMIN_TOKEN.
// Sin token configurado el cambio de precio queda deshabilitado, nunca abierto a cualquiera.
internal sealed class InterceptorDeAdministracion : Interceptor
{
    public const string Cabecera = "x-admin-token";

    private readonly TokenDeAdministracion _token;

    public InterceptorDeAdministracion(TokenDeAdministracion token)
    {
        _token = token;
    }

    public override Task<TRespuesta> UnaryServerHandler<TPedido, TRespuesta>(TPedido pedido,
        ServerCallContext contexto, UnaryServerMethod<TPedido, TRespuesta> continuacion)
    {
        if (!_token.Habilitado)
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated,
                "El cambio de precio está deshabilitado: el servidor no tiene ADMIN_TOKEN"));
        }

        if (!_token.Autoriza(contexto.RequestHeaders.GetValue(Cabecera)))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Token de administración inválido"));
        }

        return continuacion(pedido, contexto);
    }
}

// Guarda solo el resumen del token. Comparar resúmenes de largo fijo en tiempo constante no revela
// ni cuántos caracteres coinciden ni el largo del token (ataque de tiempo).
internal sealed class TokenDeAdministracion
{
    private readonly byte[]? _resumen;

    public TokenDeAdministracion(string token)
    {
        _resumen = string.IsNullOrWhiteSpace(token) ? null : Resumir(token.Trim());
    }

    public bool Habilitado => _resumen is not null;

    public bool Autoriza(string? recibido)
    {
        return _resumen is not null && !string.IsNullOrEmpty(recibido)
            && CryptographicOperations.FixedTimeEquals(_resumen, Resumir(recibido));
    }

    private static byte[] Resumir(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
