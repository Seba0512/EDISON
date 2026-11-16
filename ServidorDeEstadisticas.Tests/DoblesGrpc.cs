using System.Threading.Channels;
using Grpc.Core;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Tests;

// Contexto de una llamada gRPC sin red: permite invocar el servicio directamente y cancelar como
// lo haría el cliente.
internal sealed class ContextoDePrueba : ServerCallContext
{
    private readonly CancellationTokenSource _cancelacion = new();

    public void CancelarDesdeElCliente() => _cancelacion.Cancel();

    protected override string MethodCore => "/edison.estadisticas.Estadisticas/Prueba";
    protected override string HostCore => "localhost";
    protected override string PeerCore => "prueba";
    protected override DateTime DeadlineCore => DateTime.MaxValue;
    protected override Metadata RequestHeadersCore { get; } = new();
    protected override CancellationToken CancellationTokenCore => _cancelacion.Token;
    protected override Metadata ResponseTrailersCore { get; } = new();
    protected override Status StatusCore { get; set; }
    protected override WriteOptions? WriteOptionsCore { get; set; }
    protected override AuthContext AuthContextCore { get; } = new(null, new Dictionary<string, List<AuthProperty>>());

    protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        => throw new NotSupportedException();

    protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
}

// Lo que el servidor escribe en el stream queda en un Channel para leerlo en orden desde la prueba.
internal sealed class StreamDePrueba<T> : IServerStreamWriter<T>
{
    private readonly Channel<T> _recibidos = Channel.CreateUnbounded<T>();

    public WriteOptions? WriteOptions { get; set; }

    public Task WriteAsync(T mensaje) => WriteAsync(mensaje, CancellationToken.None);

    // Igual que el escritor real de ASP.NET Core: la implementación por defecto de la interfaz no
    // admite un token cancelable.
    public Task WriteAsync(T mensaje, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _recibidos.Writer.TryWrite(mensaje);
        return Task.CompletedTask;
    }

    public async Task<T> LeerAsync()
        => await _recibidos.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    public bool HayPendientes => _recibidos.Reader.Count > 0;
}

internal sealed class ConsultasEnMemoria : IConsultasDeEstadisticas
{
    public Dictionary<string, DatosDeEstadistica> Modelos { get; } = new(StringComparer.OrdinalIgnoreCase);
    public FiltroDeGenerales? UltimoFiltro { get; private set; }
    public ResumenGeneral Resumen { get; set; } = new(0, 0m, Array.Empty<PuestoDeRanking>());

    public Task<DatosDeEstadistica> ObtenerAsync(string modelo, CancellationToken token)
        => Task.FromResult(Modelos.TryGetValue(modelo, out DatosDeEstadistica? cifras)
            ? cifras
            : DatosDeEstadistica.SinMovimientos(modelo));

    public Task<IReadOnlyList<string>> ListarModelosAsync(CancellationToken token)
        => Task.FromResult<IReadOnlyList<string>>(Modelos.Keys.Order().ToList());

    public Task<ResumenGeneral> ObtenerGeneralesAsync(FiltroDeGenerales filtro, CancellationToken token)
    {
        UltimoFiltro = filtro;
        return Task.FromResult(Resumen);
    }
}
