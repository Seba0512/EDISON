using Grpc.Core;

namespace ClienteAdministrativo.Tests;

internal sealed record LlamadaRegistrada(string Metodo, object Pedido, Metadata Encabezados,
    DateTime? Vencimiento, CancellationToken Token);

// Reemplaza la red de un canal gRPC: registra cada llamada (método, metadata, deadline, token) y
// responde lo que la prueba indique. Así se verifica el cliente sin levantar ningún servidor.
internal sealed class InvocadorFalso : CallInvoker
{
    private readonly TaskCompletionSource _esperandoCambios =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<LlamadaRegistrada> Llamadas { get; } = new();

    public Func<object, object> Responder { get; set; } =
        _ => throw new RpcException(new Status(StatusCode.Unimplemented, "sin respuesta"));

    // Stream: primero estos cambios; después, falla, termina o espera la cancelación del cliente.
    public IReadOnlyList<object> Cambios { get; set; } = Array.Empty<object>();
    public RpcException? FallaAlTerminar { get; set; }
    public bool TerminaSolo { get; set; }

    // Se completa cuando el stream ya entregó los cambios y queda esperando uno nuevo.
    public Task EsperandoCambios => _esperandoCambios.Task;

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
    {
        Registrar(method.FullName, request, options);
        return new AsyncUnaryCall<TResponse>(Respuesta<TResponse>(request), Task.FromResult(new Metadata()),
            () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
    {
        Registrar(method.FullName, request, options);
        LectorFalso<TResponse> lector = new(Cambios.Cast<TResponse>().ToList(), this);
        return new AsyncServerStreamingCall<TResponse>(lector, Task.FromResult(new Metadata()),
            () => Status.DefaultSuccess, () => new Metadata(), () => { });
    }

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        => throw new NotSupportedException("El cliente usa solo llamadas async");

    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options)
        => throw new NotSupportedException();

    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options)
        => throw new NotSupportedException();

    private void Registrar(string metodo, object pedido, CallOptions opciones)
        => Llamadas.Add(new LlamadaRegistrada(metodo, pedido, opciones.Headers ?? new Metadata(),
            opciones.Deadline, opciones.CancellationToken));

    private Task<TResponse> Respuesta<TResponse>(object pedido)
    {
        try
        {
            return Task.FromResult((TResponse)Responder(pedido));
        }
        catch (Exception error)
        {
            return Task.FromException<TResponse>(error);
        }
    }

    private sealed class LectorFalso<T> : IAsyncStreamReader<T>
    {
        private readonly IReadOnlyList<T> _cambios;
        private readonly InvocadorFalso _invocador;
        private int _siguiente;

        public LectorFalso(IReadOnlyList<T> cambios, InvocadorFalso invocador)
        {
            _cambios = cambios;
            _invocador = invocador;
        }

        public T Current { get; private set; } = default!;

        public async Task<bool> MoveNext(CancellationToken token)
        {
            if (_siguiente < _cambios.Count)
            {
                Current = _cambios[_siguiente++];
                return true;
            }

            _invocador._esperandoCambios.TrySetResult();
            return await TerminarAsync(token);
        }

        // Igual que gRPC real: la cancelación del cliente llega como RpcException Cancelled.
        private async Task<bool> TerminarAsync(CancellationToken token)
        {
            if (_invocador.FallaAlTerminar is { } falla)
                throw falla;
            if (_invocador.TerminaSolo)
                return false;

            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw new RpcException(new Status(StatusCode.Cancelled, "Call canceled by the client."));
            }
        }
    }
}
