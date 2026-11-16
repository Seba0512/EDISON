using System.Data.Common;
using Grpc.Core;
using Grpc.Core.Interceptors;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Grpc;

// Traduce las excepciones a códigos de estado gRPC en un único lugar (§6.3), para las llamadas
// unarias y para el streaming. El detalle de un error interno se loguea y no se le envía al cliente.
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

    public override async Task ServerStreamingServerHandler<TPedido, TRespuesta>(TPedido pedido,
        IServerStreamWriter<TRespuesta> salida, ServerCallContext contexto,
        ServerStreamingServerMethod<TPedido, TRespuesta> continuacion)
    {
        try
        {
            await continuacion(pedido, salida, contexto);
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

    private RpcException Traducir(Exception error, ServerCallContext contexto)
    {
        return error switch
        {
            EstadisticaInvalidaException invalido =>
                new RpcException(new Status(StatusCode.InvalidArgument, invalido.Message)),
            DbException baseCaida =>
                Registrar(baseCaida, contexto, StatusCode.Unavailable, "Las estadísticas no están disponibles"),
            _ => Registrar(error, contexto, StatusCode.Internal, "Error interno del servidor de estadísticas")
        };
    }

    private RpcException Registrar(Exception error, ServerCallContext contexto, StatusCode estado,
        string mensaje)
    {
        _log.LogError(error, "Falló {Metodo}", contexto.Method);
        return new RpcException(new Status(estado, mensaje));
    }
}
