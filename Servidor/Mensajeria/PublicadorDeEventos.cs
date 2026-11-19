using Contratos.Eventos;
using Contratos.Mensajeria;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Servidor.Dominio.Eventos;
using Servidor.Persistencia;

namespace Servidor.Mensajeria;

// Segunda mitad de la outbox (§7.2): lee los eventos pendientes de eventos_salientes, los publica
// en el exchange topic y recién con la confirmación del broker los marca como publicados. Si el
// broker está caído o se reinicia, los eventos esperan en la base y se publican al volver (SP2).
// La entrega es at-least-once: si se corta entre publicar y marcar, el evento sale otra vez con el
// mismo MessageId y cada consumidor lo descarta (idempotencia). Corre como BackgroundService del
// host de Kestrel: sin Thread, una sola tarea asincrónica.
internal sealed class PublicadorDeEventos : BackgroundService
{
    private const string NombreDelCliente = "servidor-principal";
    private const int EventosPorTanda = 50;
    // Sin eventos, la outbox se vuelve a mirar a este ritmo: es lo que tarda como máximo un cambio
    // de precio o de stock en llegar al catálogo web.
    private static readonly TimeSpan PausaSinEventos = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PausaTrasFalla = TimeSpan.FromSeconds(5);

    private readonly OpcionesRabbit _opciones;
    private readonly MysqlEventosSalientes _eventos;
    private readonly ILogger<PublicadorDeEventos> _log;

    public PublicadorDeEventos(OpcionesRabbit opciones, MysqlEventosSalientes eventos,
        ILogger<PublicadorDeEventos> log)
    {
        _opciones = opciones;
        _eventos = eventos;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await PublicarMientrasHayaConexionAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // Broker o base caídos: lo pendiente sigue en la outbox y se reintenta con una conexión nueva.
                _log.LogWarning("No se pudieron publicar los eventos ({Motivo}); se reintenta en {Espera} s",
                    error.Message, PausaTrasFalla.TotalSeconds);
                await EsperarAsync(PausaTrasFalla, token);
            }
        }
    }

    // Publisher confirms con seguimiento: BasicPublishAsync espera el ack del broker y lanza
    // PublishException ante un nack o, por mandatory, si el mensaje no llegó a ninguna cola.
    private async Task PublicarMientrasHayaConexionAsync(CancellationToken token)
    {
        await using IConnection conexion = await ConexionRabbit.AbrirAsync(_opciones, NombreDelCliente, _log, token);
        await using IChannel canal = await conexion.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            token);
        // Declarar es idempotente: las colas de cada servicio existen aunque ese servicio no haya
        // arrancado nunca, así ningún evento se publica a un exchange sin destino.
        await Topologia.DeclararAsync(canal, token);
        while (!token.IsCancellationRequested)
        {
            IReadOnlyList<EventoDeIntegracion> pendientes =
                await _eventos.ListarPendientesAsync(EventosPorTanda, token);
            foreach (EventoDeIntegracion evento in pendientes)
            {
                await PublicarAsync(canal, evento, token);
            }

            if (pendientes.Count < EventosPorTanda)
            {
                await Task.Delay(PausaSinEventos, token);
            }
        }
    }

    private async Task PublicarAsync(IChannel canal, EventoDeIntegracion evento, CancellationToken token)
    {
        try
        {
            await canal.BasicPublishAsync(RutasDeEventos.Exchange, evento.Ruta, mandatory: true,
                FormatoDeEvento.CrearPropiedades(evento.Id, evento.Ruta, evento.CreadoUtc), evento.Cuerpo, token);
        }
        catch (PublishException rechazo)
        {
            // El broker no lo aceptó o no tenía a quién entregarlo: queda pendiente para la próxima vuelta.
            _log.LogWarning("RabbitMQ no confirmó el evento {Ruta} {IdEvento} ({Motivo}); queda pendiente",
                evento.Ruta, evento.Id, rechazo.Message);
            await _eventos.RegistrarFalloAsync(evento.Id, token);
            return;
        }

        await _eventos.MarcarPublicadoAsync(evento.Id, token);
        _log.LogInformation("Evento {Ruta} publicado ({IdEvento})", evento.Ruta, evento.Id);
    }

    private static async Task EsperarAsync(TimeSpan demora, CancellationToken token)
    {
        try
        {
            await Task.Delay(demora, token);
        }
        catch (OperationCanceledException)
        {
            // Cierre del servidor durante la espera: el bucle principal termina solo.
        }
    }
}
