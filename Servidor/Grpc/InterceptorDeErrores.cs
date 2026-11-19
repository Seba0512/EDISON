using System.Data.Common;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;
using Servidor.Dominio.Excepciones;

namespace Servidor.Grpc;

// Traduce las excepciones del dominio a códigos gRPC en un único lugar (§6.3). Los servicios gRPC
// no tienen try/catch: llaman a los mismos servicios de dominio que el protocolo TCP y dejan que
// sus excepciones lleguen hasta acá. El detalle de un error interno se registra y no se envía.
internal sealed class InterceptorDeErrores : Interceptor
{
    private readonly ILogger<InterceptorDeErrores> _log;

    public InterceptorDeErrores(ILogger<InterceptorDeErrores> log)
    {
        _log = log;
    }

    public override async Task<TRespuesta> UnaryServerHandler<TPedido, TRespuesta>(TPedido pedido,
        ServerCallContext contexto, UnaryServerMethod<TPedido, TRespuesta> continuacion)
    {
        try
        {
            return await continuacion(pedido, contexto);
        }
        catch (Exception error) when (DebeTraducirse(error, contexto))
        {
            throw Traducir(error, contexto);
        }
    }

    // Una RpcException ya trae su estado, y la cancelación del propio cliente no es un error.
    private static bool DebeTraducirse(Exception error, ServerCallContext contexto)
        => error is not RpcException
           && !(error is OperationCanceledException && contexto.CancellationToken.IsCancellationRequested);

    // El orden importa: las excepciones específicas heredan de DominioException.
    private RpcException Traducir(Exception error, ServerCallContext contexto)
    {
        return error switch
        {
            CredencialesInvalidasException credenciales => Estado(StatusCode.Unauthenticated, credenciales),
            RecursoInexistenteException inexistente => Estado(StatusCode.NotFound, inexistente),
            AccesoDenegadoException denegado => Estado(StatusCode.PermissionDenied, denegado),
            DominioException regla => Estado(StatusCode.FailedPrecondition, regla),
            DbException baseCaida =>
                Registrar(baseCaida, contexto, StatusCode.Unavailable, "La base de datos no está disponible"),
            _ => Registrar(error, contexto, StatusCode.Internal, "Error interno del servidor principal")
        };
    }

    private static RpcException Estado(StatusCode codigo, Exception error)
        => new(new Status(codigo, error.Message));

    private RpcException Registrar(Exception error, ServerCallContext contexto, StatusCode codigo,
        string mensaje)
    {
        _log.LogError(error, "Falló {Metodo}", contexto.Method);
        return new RpcException(new Status(codigo, mensaje));
    }
}
