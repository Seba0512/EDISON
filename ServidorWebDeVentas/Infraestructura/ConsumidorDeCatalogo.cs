using Contratos.Mensajeria;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas.Infraestructura;

// CWP3: escucha modelo.* en una cola propia de esta instancia (exclusiva, auto-delete, con nombre
// generado: §7.1) y reenvía cada cambio a los navegadores conectados. No es durable a propósito:
// si el servidor web está apagado no hay nadie mirando, y al volver el navegador pide la foto
// completa por REST. Reusa el esqueleto común de consumidores (ack manual, dead-letter).
internal sealed class ConsumidorDeCatalogo : ConsumidorDeCola
{
    // Los mensajes se difunden y se confirman enseguida: no hace falta ir de a uno como en una work queue.
    private const ushort Prefetch = 50;

    private readonly CentralDeCatalogo _central;

    public ConsumidorDeCatalogo(OpcionesRabbit opciones, CentralDeCatalogo central,
        ILogger<ConsumidorDeCatalogo> log) : base(opciones, log)
    {
        _central = central;
    }

    protected override string Cola => "web.catalogo";

    protected override string NombreDelCliente => $"web@{Environment.MachineName}";

    protected override ushort MensajesSinConfirmar => Prefetch;

    protected override Task<string> DeclararColaAsync(IChannel canal, CancellationToken token)
        => Topologia.DeclararColaDeCatalogoAsync(canal, token);

    // Tras una caída de RabbitMQ la cola exclusiva vuelve vacía: los cambios publicados mientras no
    // existía no llegan. Se cierran los WebSockets y cada navegador se reconecta y vuelve a pedir la
    // foto completa del catálogo, que ya los incluye.
    protected override Task AlRecuperarLaConexionAsync(CancellationToken token)
        => _central.ReconectarATodosAsync();

    protected override async Task ProcesarAsync(EventoRecibido evento, CancellationToken token)
    {
        if (CambiosDelCatalogo.IntentarTraducir(evento, out string mensaje))
        {
            await _central.DifundirAsync(mensaje, token);
        }
    }
}
