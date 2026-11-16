using Contratos.Eventos;
using RabbitMQ.Client;

namespace Contratos.Mensajeria;

// Topología de RabbitMQ (§7.1), declarada por código desde un único lugar. La declaran el
// publicador y todos los consumidores al arrancar: declarar es idempotente, y así la cola de un
// servicio existe y guarda sus eventos aunque ese servicio nunca haya arrancado (SP2, sin pérdida).
public static class Topologia
{
    public const string ColaEstadisticas = "estadisticas.eventos";
    public const string ColaComprobantes = "comprobantes.ventas";
    public const string ColaMuertos = "edison.muertos";

    private const string ArgumentoDeadLetter = "x-dead-letter-exchange";
    private const string SinRoutingKey = "";

    // SP2: cada servicio recibe únicamente los eventos que le interesan.
    public static readonly IReadOnlyList<string> RutasDeEstadisticas = new[]
    {
        RutasDeEventos.ReservaConfirmada, RutasDeEventos.ReservaCancelada,
        RutasDeEventos.VentaRegistrada, RutasDeEventos.TodosLosModelos
    };

    public static readonly IReadOnlyList<string> RutasDeComprobantes = new[]
    {
        RutasDeEventos.VentaRegistrada
    };

    public static readonly IReadOnlyList<string> RutasDeCatalogo = new[]
    {
        RutasDeEventos.TodosLosModelos
    };

    public static async Task DeclararAsync(IChannel canal, CancellationToken token = default)
    {
        await DeclararExchangesAsync(canal, token);
        await DeclararColaDeMuertosAsync(canal, token);
        await DeclararColaDurableAsync(canal, ColaEstadisticas, RutasDeEstadisticas, token);
        await DeclararColaDurableAsync(canal, ColaComprobantes, RutasDeComprobantes, token);
    }

    // CWP3: cada instancia del servidor web tiene su propia cola, con nombre generado por el broker,
    // exclusiva y que se borra al desconectarse. Así todas las instancias reciben todos los cambios
    // del catálogo (difusión) y no quedan colas huérfanas acumulando mensajes. Devuelve el nombre.
    public static async Task<string> DeclararColaDeCatalogoAsync(IChannel canal,
        CancellationToken token = default)
    {
        QueueDeclareOk cola = await canal.QueueDeclareAsync(string.Empty, durable: false,
            exclusive: true, autoDelete: true, cancellationToken: token);
        await VincularAsync(canal, cola.QueueName, RutasDeCatalogo, token);
        return cola.QueueName;
    }

    private static async Task DeclararExchangesAsync(IChannel canal, CancellationToken token)
    {
        await canal.ExchangeDeclareAsync(RutasDeEventos.Exchange, ExchangeType.Topic,
            durable: true, autoDelete: false, cancellationToken: token);
        await canal.ExchangeDeclareAsync(RutasDeEventos.ExchangeMuertos, ExchangeType.Fanout,
            durable: true, autoDelete: false, cancellationToken: token);
    }

    // Los mensajes envenenados (rechazados por segunda vez) terminan acá para inspeccionarlos en el
    // panel, sin frenar la cola de origen.
    private static async Task DeclararColaDeMuertosAsync(IChannel canal, CancellationToken token)
    {
        await canal.QueueDeclareAsync(ColaMuertos, durable: true, exclusive: false,
            autoDelete: false, cancellationToken: token);
        await canal.QueueBindAsync(ColaMuertos, RutasDeEventos.ExchangeMuertos, SinRoutingKey,
            cancellationToken: token);
    }

    private static async Task DeclararColaDurableAsync(IChannel canal, string nombre,
        IReadOnlyList<string> rutas, CancellationToken token)
    {
        Dictionary<string, object?> argumentos = new()
        {
            [ArgumentoDeadLetter] = RutasDeEventos.ExchangeMuertos
        };
        await canal.QueueDeclareAsync(nombre, durable: true, exclusive: false, autoDelete: false,
            arguments: argumentos, cancellationToken: token);
        await VincularAsync(canal, nombre, rutas, token);
    }

    private static async Task VincularAsync(IChannel canal, string cola,
        IReadOnlyList<string> rutas, CancellationToken token)
    {
        foreach (string ruta in rutas)
        {
            await canal.QueueBindAsync(cola, RutasDeEventos.Exchange, ruta, cancellationToken: token);
        }
    }
}
