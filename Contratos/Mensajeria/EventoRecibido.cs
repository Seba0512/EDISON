using RabbitMQ.Client.Events;

namespace Contratos.Mensajeria;

// Lo que un consumidor necesita de una entrega, sin depender de RabbitMQ: el id del evento (para
// la idempotencia), la routing key (qué evento es) y el cuerpo. El cuerpo se copia porque el
// buffer de la entrega solo es válido mientras dura el manejador.
public sealed class EventoRecibido
{
    public EventoRecibido(Guid id, string ruta, ReadOnlyMemory<byte> cuerpo)
    {
        Id = id;
        Ruta = ruta;
        Cuerpo = cuerpo;
    }

    public Guid Id { get; }
    public string Ruta { get; }
    public ReadOnlyMemory<byte> Cuerpo { get; }

    // Sin un MessageId que sea un Guid no hay forma de deduplicar: es un mensaje mal formado.
    public static EventoRecibido Desde(BasicDeliverEventArgs entrega)
    {
        if (!Guid.TryParse(entrega.BasicProperties.MessageId, out Guid id))
        {
            throw new EventoInvalidoException(
                $"El mensaje no trae un MessageId válido: '{entrega.BasicProperties.MessageId}'");
        }

        return new EventoRecibido(id, entrega.RoutingKey, entrega.Body.ToArray());
    }

    public TEvento Leer<TEvento>() => FormatoDeEvento.Deserializar<TEvento>(Cuerpo);
}

// Un evento que no respeta el contrato: no se va a poder procesar aunque se reintente, así que
// termina en la cola de muertos.
public sealed class EventoInvalidoException : Exception
{
    public EventoInvalidoException(string mensaje) : base(mensaje)
    {
    }

    public EventoInvalidoException(string mensaje, Exception causaOriginal)
        : base(mensaje, causaOriginal)
    {
    }
}
