using Microsoft.Extensions.Hosting;

namespace ServidorDePagos.Infraestructura;

// Primer servicio que arranca el host: el procesador y Kestrel empiezan recién cuando la base
// responde. Si nunca responde, el arranque falla con el error de MySQL.
internal sealed class EsperaDeLaBaseDeDatos : IHostedService
{
    private const int Intentos = 15;
    private static readonly TimeSpan DemoraEntreIntentos = TimeSpan.FromSeconds(2);

    private readonly FabricaDeConexionesMysql _conexiones;

    public EsperaDeLaBaseDeDatos(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public Task StartAsync(CancellationToken token)
    {
        return _conexiones.EsperarDisponibilidadAsync(Intentos, DemoraEntreIntentos, token);
    }

    public Task StopAsync(CancellationToken token)
    {
        return Task.CompletedTask;
    }
}
