using Contratos.Principal;
using Grpc.Core;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// Cliente gRPC de Reservas contra un CallInvoker falso: qué manda, con qué deadline y cómo traduce
// los errores de la §6.3.
internal static class ReservasRemotasTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("G01 ReservarParaPago manda los ids y el usuario, con deadline de 5 s", Reservar);
        yield return new("G02 los códigos gRPC se traducen según la §6.3", TraduceErrores);
        yield return new("G03 LiberarPago manda la reserva y el pago", Liberar);
    }

    private static async Task Reservar()
    {
        InvocadorFalso invocador = new(_ => new ReservaParaPago
        {
            IdReserva = "6f1c2a7e-0000-4000-8000-000000000001", Modelo = "Model Y", Importe = 52000
        });
        PedidoDeReserva pedido = new(Guid.Parse("6f1c2a7e-0000-4000-8000-000000000001"), "juan", Guid.NewGuid());
        DateTime antes = DateTime.UtcNow;

        ReservaAPagar reserva = await Cliente(invocador).ReservarParaPagoAsync(pedido, CancellationToken.None);

        SolicitudDePago enviada = (SolicitudDePago)invocador.UltimoPedido!;
        Exigir(enviada.IdReserva == pedido.IdReserva.ToString() && enviada.Usuario == "juan"
            && enviada.IdPago == pedido.IdPago.ToString(), "Manda reserva, usuario y pago");
        Exigir(invocador.UltimoDeadline is DateTime deadline
            && deadline > antes && deadline <= DateTime.UtcNow.AddSeconds(5), "Lleva deadline de 5 s");
        Exigir(reserva == new ReservaAPagar(pedido.IdReserva, "juan", "Model Y", 52000),
            "Devuelve lo que confirmó SP con el usuario del pedido");
    }

    private static async Task TraduceErrores()
    {
        await Traduce<DatosInvalidosException>(StatusCode.InvalidArgument);
        await Traduce<RecursoInexistenteException>(StatusCode.NotFound);
        await Traduce<AccesoDenegadoException>(StatusCode.PermissionDenied);
        await Traduce<DominioException>(StatusCode.FailedPrecondition);
        await Traduce<PrincipalNoDisponibleException>(StatusCode.Unavailable);
        await Traduce<PrincipalNoDisponibleException>(StatusCode.DeadlineExceeded);
        await Traduce<RpcException>(StatusCode.Internal);
    }

    private static async Task Liberar()
    {
        InvocadorFalso invocador = new(_ => new Vacio());
        Pago pago = PagoTests.Nuevo();
        await Cliente(invocador).LiberarPagoAsync(pago, CancellationToken.None);
        LiberacionDePago enviada = (LiberacionDePago)invocador.UltimoPedido!;
        Exigir(enviada.IdReserva == pago.IdReserva.ToString() && enviada.IdPago == pago.Id.ToString(),
            "Manda la reserva y el pago");
        Exigir(invocador.UltimoDeadline is not null, "También lleva deadline");
    }

    private static async Task Traduce<TEsperada>(StatusCode codigo) where TEsperada : Exception
    {
        InvocadorFalso invocador = new(_ => throw new RpcException(new Status(codigo, "detalle de SP")));
        PedidoDeReserva pedido = new(Guid.NewGuid(), "juan", Guid.NewGuid());
        Exception error = await Excepcion<Exception>(
            () => Cliente(invocador).ReservarParaPagoAsync(pedido, CancellationToken.None));
        Exigir(error.GetType() == typeof(TEsperada),
            $"{codigo} debía traducirse a {typeof(TEsperada).Name} y fue {error.GetType().Name}");
    }

    private static ReservasRemotas Cliente(InvocadorFalso invocador)
    {
        return new ReservasRemotas(new Reservas.ReservasClient(invocador));
    }

    // Responde las llamadas unarias con la función dada y anota el pedido y el deadline.
    private sealed class InvocadorFalso : CallInvoker
    {
        private readonly Func<object, object> _responder;

        public InvocadorFalso(Func<object, object> responder)
        {
            _responder = responder;
        }

        public object? UltimoPedido { get; private set; }

        public DateTime? UltimoDeadline { get; private set; }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            UltimoPedido = request;
            UltimoDeadline = options.Deadline;
            Task<TResponse> respuesta = Responder<TResponse>(request);
            return new AsyncUnaryCall<TResponse>(respuesta, Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
            => throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
            => throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options)
            => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options)
            => throw new NotSupportedException();

        private Task<TResponse> Responder<TResponse>(object pedido)
        {
            try
            {
                return Task.FromResult((TResponse)_responder(pedido));
            }
            catch (Exception error)
            {
                return Task.FromException<TResponse>(error);
            }
        }
    }
}
