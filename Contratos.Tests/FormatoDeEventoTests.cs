using System.Text;
using System.Text.Json;
using Contratos.Eventos;
using Contratos.Mensajeria;
using RabbitMQ.Client;
using static Contratos.Tests.Verificaciones;

namespace Contratos.Tests;

// El formato del mensaje (§7.3) lo comparten publicador y consumidores: JSON camelCase con los
// nombres de campo de la §7.4 y propiedades AMQP que permiten deduplicar.
internal static class FormatoDeEventoTests
{
    private static readonly DateTime Creado = new(2026, 11, 20, 15, 4, 5, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("E01 el cuerpo usa los nombres camelCase del contrato", NombresDelContrato);
        yield return new("E02 serializar y deserializar conserva el evento", IdaYVuelta);
        yield return new("E03 un cuerpo vacío o nulo es un mensaje envenenado", CuerpoInvalido);
        yield return new("E04 las propiedades AMQP son persistentes y llevan el id del evento",
            Propiedades);
    }

    private static VentaRegistrada Venta() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "juan", "Model Y", "SUV eléctrico", 52000m, Creado, null);

    private static Task NombresDelContrato()
    {
        string json = Encoding.UTF8.GetString(FormatoDeEvento.Serializar(Venta()));
        string[] campos =
        {
            "\"idVenta\"", "\"idReserva\"", "\"idPago\"", "\"usuario\"", "\"modelo\"",
            "\"descripcionModelo\"", "\"importe\":52000", "\"fecha\":\"2026-11-20T15:04:05Z\"",
            "\"urlWebhook\":null"
        };
        foreach (string campo in campos)
        {
            Exigir(json.Contains(campo), $"El cuerpo debe contener {campo}: {json}");
        }

        return Task.CompletedTask;
    }

    private static Task IdaYVuelta()
    {
        VentaRegistrada venta = Venta();
        Exigir(FormatoDeEvento.Deserializar<VentaRegistrada>(FormatoDeEvento.Serializar(venta)) == venta,
            "La venta debe volver igual");
        ModeloActualizado modelo = new("Model 3", 45000m, 10, 7, Creado);
        Exigir(FormatoDeEvento.Deserializar<ModeloActualizado>(FormatoDeEvento.Serializar(modelo)) == modelo,
            "El modelo debe volver igual");
        return Task.CompletedTask;
    }

    private static Task CuerpoInvalido()
    {
        byte[][] invalidos =
        {
            Encoding.UTF8.GetBytes("null"), Array.Empty<byte>(), Encoding.UTF8.GetBytes("{no json")
        };
        foreach (byte[] cuerpo in invalidos)
        {
            Excepcion<JsonException>(() => FormatoDeEvento.Deserializar<VentaRegistrada>(cuerpo));
        }

        return Task.CompletedTask;
    }

    private static Task Propiedades()
    {
        Guid id = Guid.NewGuid();
        BasicProperties propiedades =
            FormatoDeEvento.CrearPropiedades(id, RutasDeEventos.VentaRegistrada, Creado);
        Exigir(propiedades.MessageId == id.ToString("D"), "MessageId debe ser el id del evento");
        Exigir(propiedades.Type == RutasDeEventos.VentaRegistrada, "Type debe ser la routing key");
        Exigir(propiedades.ContentType == "application/json", "ContentType debe ser JSON");
        Exigir(propiedades.Persistent, "El mensaje debe sobrevivir a un reinicio del broker");
        Exigir(propiedades.Timestamp.UnixTime == new DateTimeOffset(Creado).ToUnixTimeSeconds(),
            "Timestamp debe ser el momento de creación");
        return Task.CompletedTask;
    }
}
