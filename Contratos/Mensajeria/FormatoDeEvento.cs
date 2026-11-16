using System.Text.Json;
using RabbitMQ.Client;

namespace Contratos.Mensajeria;

// Formato de todo mensaje de integración (§7.3), compartido por quien publica y por quien consume
// para que no diverjan: cuerpo JSON camelCase y propiedades AMQP fijas. El MessageId es el id del
// evento (el de la outbox), que cada consumidor usa para descartar reentregas (idempotencia).
public static class FormatoDeEvento
{
    public const string TipoDeContenido = "application/json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static byte[] Serializar<TEvento>(TEvento evento)
        => JsonSerializer.SerializeToUtf8Bytes(evento, Json);

    // Un cuerpo vacío o que no corresponde al evento es un mensaje envenenado: se informa con una
    // excepción para que el consumidor lo rechace y termine en la cola de muertos.
    public static TEvento Deserializar<TEvento>(ReadOnlyMemory<byte> cuerpo)
    {
        return JsonSerializer.Deserialize<TEvento>(cuerpo.Span, Json)
               ?? throw new JsonException($"El cuerpo no contiene un {typeof(TEvento).Name}");
    }

    public static BasicProperties CrearPropiedades(Guid idEvento, string rutaDelEvento,
        DateTime creadoUtc)
    {
        return new BasicProperties
        {
            MessageId = idEvento.ToString("D"),
            Type = rutaDelEvento,
            ContentType = TipoDeContenido,
            Persistent = true,
            Timestamp = new AmqpTimestamp(new DateTimeOffset(creadoUtc, TimeSpan.Zero)
                .ToUnixTimeSeconds())
        };
    }
}
