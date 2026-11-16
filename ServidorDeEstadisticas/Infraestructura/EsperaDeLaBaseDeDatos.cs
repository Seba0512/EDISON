namespace ServidorDeEstadisticas.Infraestructura;

// Se registra antes que el consumidor: el host arranca los servicios en orden, así no se toma
// ningún evento de la cola sin una base donde proyectarlo (los eventos esperan en RabbitMQ).
internal sealed class EsperaDeLaBaseDeDatos : IHostedService
{
    private const int Intentos = 30;
    private static readonly TimeSpan DemoraEntreIntentos = TimeSpan.FromSeconds(2);

    private readonly FabricaDeConexionesMysql _conexiones;

    public EsperaDeLaBaseDeDatos(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public Task StartAsync(CancellationToken token)
        => _conexiones.EsperarDisponibilidadAsync(Intentos, DemoraEntreIntentos, token);

    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
}
