using System.Data.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Contratos.Mensajeria;

// Esqueleto común de los consumidores de eventos (Template Method): conectar, declarar la
// topología, limitar los mensajes en vuelo, consumir con ack manual y decidir qué hacer ante un
// error. Cada servicio solo dice qué cola consume y cómo procesa un evento (ProcesarAsync).
//
// Garantías (§7.2): el ack va después de procesar, así que si el proceso muere a mitad RabbitMQ
// reentrega el mensaje; un error transitorio (base caída) devuelve el mensaje a la cola sin
// descartarlo; un mensaje que falla dos veces (envenenado) va a edison.muertos y la cola sigue.
public abstract class ConsumidorDeCola : BackgroundService
{
    private static readonly TimeSpan EsperaAnteErrorTransitorio = TimeSpan.FromSeconds(5);

    private readonly OpcionesRabbit _opciones;
    private CancellationToken _detener;

    protected ConsumidorDeCola(OpcionesRabbit opciones, ILogger log)
    {
        _opciones = opciones;
        Log = log;
    }

    protected ILogger Log { get; }

    protected abstract string Cola { get; }

    // Aparece en la pestaña Connections del panel de RabbitMQ.
    protected abstract string NombreDelCliente { get; }

    // prefetch: cuántos mensajes puede tener sin confirmar a la vez. Con 1, un consumidor ocupado
    // no acapara mensajes y el reparto entre instancias es justo (work queue).
    protected virtual ushort MensajesSinConfirmar => 1;

    protected abstract Task ProcesarAsync(EventoRecibido evento, CancellationToken token);

    // Solo lo que se arregla esperando (base caída, deadlock, timeout). Un error permanente de la
    // base (por ejemplo una restricción violada) no se reencola para siempre: es un envenenado.
    protected virtual bool EsTransitorio(Exception error)
        => error is DbException { IsTransient: true } or TimeoutException;

    // Hook del Template Method: qué cola se consume. Por defecto, la durable de nombre fijo que ya
    // declaró la topología. El servidor web lo redefine para declarar su cola exclusiva, con nombre
    // generado por el broker (Topologia.DeclararColaDeCatalogoAsync).
    protected virtual Task<string> DeclararColaAsync(IChannel canal, CancellationToken token)
        => Task.FromResult(Cola);

    // Hook del Template Method: corre cuando la recuperación automática reabrió la conexión y volvió
    // a declarar la cola. Una cola durable no pierde nada mientras el broker está caído, pero una
    // exclusiva se recrea vacía: su consumidor puede compensar acá los eventos que no recibió.
    protected virtual Task AlRecuperarLaConexionAsync(CancellationToken token) => Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken detener)
    {
        _detener = detener;
        await using IConnection conexion =
            await ConexionRabbit.AbrirAsync(_opciones, NombreDelCliente, Log, detener);
        conexion.RecoverySucceededAsync += (_, _) => AtenderRecuperacionAsync();
        await using IChannel canal = await conexion.CreateChannelAsync(cancellationToken: detener);
        await Topologia.DeclararAsync(canal, detener);
        string cola = await DeclararColaAsync(canal, detener);
        await canal.BasicQosAsync(0, MensajesSinConfirmar, global: false, detener);
        AsyncEventingBasicConsumer consumidor = new(canal);
        consumidor.ReceivedAsync += (_, entrega) => AtenderAsync(canal, entrega);
        await canal.BasicConsumeAsync(cola, autoAck: false, consumidor, detener);
        Log.LogInformation("Consumiendo la cola {Cola}", cola);
        await EsperarDetencionAsync(detener);
        await CerrarAsync(canal, conexion);
    }

    // Borde del evento de la conexión: un error del hook no puede tirar el servicio.
    private async Task AtenderRecuperacionAsync()
    {
        Log.LogInformation("Conexión con RabbitMQ recuperada; consumiendo de nuevo la cola");
        try
        {
            await AlRecuperarLaConexionAsync(_detener);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.LogWarning(error, "No se pudo completar la acción posterior a la recuperación");
        }
    }

    private async Task AtenderAsync(IChannel canal, BasicDeliverEventArgs entrega)
    {
        try
        {
            await ProcesarAsync(EventoRecibido.Desde(entrega), _detener);
            await canal.BasicAckAsync(entrega.DeliveryTag, multiple: false);
        }
        catch (OperationCanceledException) when (_detener.IsCancellationRequested)
        {
            // Sin ack: al cerrar el canal, RabbitMQ devuelve el mensaje a la cola.
            Log.LogInformation("Se detiene sin confirmar {Id}; RabbitMQ lo reentrega",
                entrega.BasicProperties.MessageId);
        }
        catch (AlreadyClosedException cerrado)
        {
            Log.LogWarning("El canal se cerró antes de confirmar {Id}: {Motivo}",
                entrega.BasicProperties.MessageId, cerrado.Message);
        }
        catch (Exception error)
        {
            await RechazarAsync(canal, entrega, error);
        }
    }

    // Borde del consumidor: ningún error de un mensaje puede tirar el servicio.
    private async Task RechazarAsync(IChannel canal, BasicDeliverEventArgs entrega, Exception error)
    {
        string id = entrega.BasicProperties.MessageId ?? "(sin id)";
        try
        {
            if (EsTransitorio(error))
            {
                await DevolverALaColaAsync(canal, entrega, id, error);
                return;
            }

            bool reintentar = !entrega.Redelivered;
            Log.LogError(error, "No se pudo procesar {Ruta} {Id}; {Destino}", entrega.RoutingKey, id,
                reintentar ? "se reintenta una vez" : "va a la cola de muertos");
            await canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: reintentar);
        }
        catch (Exception rechazoFallido) when (rechazoFallido is AlreadyClosedException
                                                   or OperationCanceledException)
        {
            Log.LogWarning("No se pudo rechazar {Id}: {Motivo}", id, rechazoFallido.Message);
        }
    }

    // Esperar antes de devolverlo evita reintentar en un bucle mientras la base sigue caída.
    private async Task DevolverALaColaAsync(IChannel canal, BasicDeliverEventArgs entrega, string id,
        Exception error)
    {
        Log.LogWarning("Error transitorio con {Id} ({Motivo}); vuelve a la cola en {Espera} s",
            id, error.Message, EsperaAnteErrorTransitorio.TotalSeconds);
        await Task.Delay(EsperaAnteErrorTransitorio, _detener);
        await canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: true);
    }

    private static async Task EsperarDetencionAsync(CancellationToken detener)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, detener);
        }
        catch (OperationCanceledException)
        {
            // El host pidió detenerse: se cierra en orden.
        }
    }

    private async Task CerrarAsync(IChannel canal, IConnection conexion)
    {
        try
        {
            await canal.CloseAsync();
            await conexion.CloseAsync();
        }
        catch (AlreadyClosedException)
        {
            Log.LogInformation("La conexión con RabbitMQ ya estaba cerrada");
        }
    }
}
