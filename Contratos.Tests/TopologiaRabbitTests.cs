using System.Text;
using Contratos.Eventos;
using Contratos.Mensajeria;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using static Contratos.Tests.Verificaciones;

namespace Contratos.Tests;

// Topología contra un RabbitMQ real (§7.1 y §7.2). Las colas tienen nombre fijo, así que la prueba
// exige que estén vacías y sin consumidores (broker de desarrollo, antes de levantar SEC y SC) y
// al terminar purga lo que publicó: no deja eventos falsos que después procesaría un consumidor.
internal static class TopologiaRabbitTests
{
    private const string NombreDelCliente = "edison-contratos-tests";
    private static readonly TimeSpan EsperaMaxima = TimeSpan.FromSeconds(5);
    private static readonly string[] ColasDurables =
    {
        Topologia.ColaEstadisticas, Topologia.ColaComprobantes, Topologia.ColaMuertos
    };

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("R01 declarar dos veces es idempotente y crea las colas durables",
            () => ConBroker(DeclaracionIdempotente));
        yield return new("R02 cada cola recibe solo los eventos que le interesan (SP2)",
            () => ConBroker(RuteoSelectivo));
        yield return new("R03 un evento sin cola que lo reciba vuelve al publicador (mandatory)",
            () => ConBroker(RuteoInexistente));
        yield return new("R04 un rechazo sin reencolar termina en edison.muertos",
            () => ConBroker(MensajeEnvenenado));
        yield return new("R05 cada instancia web recibe todos los cambios y su cola se borra al cerrar",
            () => ConBroker(ColasDeCatalogo));
    }

    private static async Task ConBroker(Func<IChannel, Task> prueba)
    {
        ConnectionFactory fabrica = OpcionesRabbit.Cargar().CrearFabrica(NombreDelCliente);
        await using IConnection conexion = await fabrica.CreateConnectionAsync();
        await using IChannel canal = await conexion.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));
        await Topologia.DeclararAsync(canal);
        await ExigirColasLibresAsync(canal);
        try
        {
            await prueba(canal);
        }
        finally
        {
            await PurgarAsync(conexion);
        }
    }

    private static async Task ExigirColasLibresAsync(IChannel canal)
    {
        foreach (string cola in ColasDurables)
        {
            QueueDeclareOk estado = await canal.QueueDeclarePassiveAsync(cola);
            Exigir(estado.MessageCount == 0 && estado.ConsumerCount == 0,
                $"La cola {cola} debe estar vacía y sin consumidores para esta prueba " +
                $"(mensajes={estado.MessageCount}, consumidores={estado.ConsumerCount})");
        }
    }

    // Con un canal nuevo: si la prueba falló por un error de protocolo, el broker ya cerró el suyo.
    private static async Task PurgarAsync(IConnection conexion)
    {
        await using IChannel canal = await conexion.CreateChannelAsync();
        foreach (string cola in ColasDurables)
        {
            await canal.QueuePurgeAsync(cola);
        }
    }

    private static async Task DeclaracionIdempotente(IChannel canal)
    {
        await Topologia.DeclararAsync(canal);
        foreach (string cola in ColasDurables)
        {
            await canal.QueueDeclarePassiveAsync(cola);
        }
    }

    private static async Task RuteoSelectivo(IChannel canal)
    {
        string[] rutas =
        {
            RutasDeEventos.ReservaConfirmada, RutasDeEventos.ReservaCancelada,
            RutasDeEventos.VentaRegistrada, RutasDeEventos.ModeloActualizado,
            RutasDeEventos.ModeloEliminado
        };
        foreach (string ruta in rutas)
        {
            await PublicarAsync(canal, ruta);
        }

        await ExigirMensajesAsync(canal, Topologia.ColaEstadisticas, (uint)rutas.Length);
        await ExigirMensajesAsync(canal, Topologia.ColaComprobantes, 1);
        BasicGetResult? venta = await canal.BasicGetAsync(Topologia.ColaComprobantes, autoAck: true);
        Exigir(venta?.BasicProperties.Type == RutasDeEventos.VentaRegistrada,
            "Comprobantes solo debe recibir venta.registrada");
    }

    private static async Task RuteoInexistente(IChannel canal)
    {
        try
        {
            await PublicarAsync(canal, "reserva.creada");
        }
        catch (PublishException devuelto) when (devuelto.IsReturn)
        {
            return;
        }

        throw new InvalidOperationException("El broker debía devolver el evento sin cola");
    }

    private static async Task MensajeEnvenenado(IChannel canal)
    {
        Guid id = await PublicarAsync(canal, RutasDeEventos.VentaRegistrada);
        BasicGetResult? entrega = await canal.BasicGetAsync(Topologia.ColaComprobantes, autoAck: false);
        Exigir(entrega is not null, "La venta debía llegar a comprobantes");
        await canal.BasicNackAsync(entrega!.DeliveryTag, multiple: false, requeue: false);
        await ExigirMensajesAsync(canal, Topologia.ColaMuertos, 1);
        BasicGetResult? muerto = await canal.BasicGetAsync(Topologia.ColaMuertos, autoAck: true);
        Exigir(muerto?.BasicProperties.MessageId == id.ToString("D"),
            "En edison.muertos debe estar el mismo mensaje rechazado");
    }

    private static async Task ColasDeCatalogo(IChannel canal)
    {
        ConnectionFactory fabrica = OpcionesRabbit.Cargar().CrearFabrica(NombreDelCliente);
        IConnection primeraWeb = await fabrica.CreateConnectionAsync();
        await using IConnection segundaWeb = await fabrica.CreateConnectionAsync();
        (IChannel canalPrimera, string primera) = await DeclararCatalogoAsync(primeraWeb);
        (IChannel canalSegunda, string segunda) = await DeclararCatalogoAsync(segundaWeb);
        Exigir(primera != segunda, "Cada instancia web debe tener su propia cola");

        await PublicarAsync(canal, RutasDeEventos.ModeloActualizado);
        await ExigirMensajesAsync(canalPrimera, primera, 1);
        await ExigirMensajesAsync(canalSegunda, segunda, 1);

        await primeraWeb.CloseAsync();
        await primeraWeb.DisposeAsync();
        await ExigirColaBorradaAsync(segundaWeb, primera);
    }

    // Una cola exclusiva solo se puede usar desde la conexión que la declaró: por eso cada
    // instancia consulta la suya con su propio canal.
    private static async Task<(IChannel Canal, string Cola)> DeclararCatalogoAsync(
        IConnection conexion)
    {
        IChannel canal = await conexion.CreateChannelAsync();
        return (canal, await Topologia.DeclararColaDeCatalogoAsync(canal));
    }

    private static async Task ExigirColaBorradaAsync(IConnection conexion, string cola)
    {
        await using IChannel canal = await conexion.CreateChannelAsync();
        try
        {
            await canal.QueueDeclarePassiveAsync(cola);
        }
        catch (OperationInterruptedException noExiste)
        {
            Exigir(noExiste.ShutdownReason?.ReplyCode == Constants.NotFound,
                $"La cola {cola} debía no existir: {noExiste.Message}");
            return;
        }

        throw new InvalidOperationException($"La cola exclusiva {cola} debía borrarse al cerrar");
    }

    // Con confirms: cuando termina, el broker ya guardó el mensaje en sus colas (o lo devolvió).
    private static async Task<Guid> PublicarAsync(IChannel canal, string ruta)
    {
        Guid id = Guid.NewGuid();
        BasicProperties propiedades = FormatoDeEvento.CrearPropiedades(id, ruta, DateTime.UtcNow);
        byte[] cuerpo = Encoding.UTF8.GetBytes("{\"prueba\":true}");
        await canal.BasicPublishAsync(RutasDeEventos.Exchange, ruta, mandatory: true,
            propiedades, cuerpo);
        return id;
    }

    private static async Task ExigirMensajesAsync(IChannel canal, string cola, uint esperados)
    {
        DateTime limite = DateTime.UtcNow.Add(EsperaMaxima);
        uint actuales = 0;
        while (DateTime.UtcNow < limite)
        {
            actuales = (await canal.QueueDeclarePassiveAsync(cola)).MessageCount;
            if (actuales == esperados)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            $"La cola {cola} tiene {actuales} mensajes y se esperaban {esperados}");
    }
}
