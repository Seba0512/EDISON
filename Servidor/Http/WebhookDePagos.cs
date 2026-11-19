using System.Data.Common;
using System.Text.Json;
using Contratos.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Servicios;

namespace Servidor.Http;

// SP3: recibe el aviso pago.acreditado del servidor de pagos (§8.3). La firma HMAC-SHA256 se
// verifica sobre el cuerpo crudo, antes de deserializar: un JSON reformateado ya no coincidiría y
// un cuerpo sin firma válida no llega a interpretarse. Las respuestas siguen el contrato con SGP:
// 2xx venta registrada (nueva o repetida), 401 firma, 4xx regla de negocio (no se reintenta) y 503
// si la base no responde (se reintenta).
internal static class WebhookDePagos
{
    private const long TamañoMaximoDelCuerpo = 16 * 1024;

    private static readonly JsonSerializerOptions Formato = new(JsonSerializerDefaults.Web);

    public static void Mapear(IEndpointRouteBuilder rutas)
    {
        rutas.MapPost(RutasHttp.WebhookDePagos, RecibirAsync);
    }

    private static async Task<IResult> RecibirAsync(HttpRequest pedido, FirmaDeWebhook firma,
        ServicioDeVentas ventas, ILoggerFactory registros, CancellationToken token)
    {
        ILogger log = registros.CreateLogger(typeof(WebhookDePagos));
        byte[]? cuerpo = await LeerCuerpoAsync(pedido, token);
        if (cuerpo is null)
        {
            return Problema(StatusCodes.Status413PayloadTooLarge, "El aviso supera el tamaño permitido");
        }

        if (!firma.EsValida(cuerpo, pedido.Headers[FirmaDeWebhook.CabeceraFirma].ToString()))
        {
            log.LogWarning("Webhook de pagos con firma inválida desde {Origen}: no se registra nada",
                pedido.HttpContext.Connection.RemoteIpAddress);
            return Problema(StatusCodes.Status401Unauthorized, "Firma inválida");
        }

        if (pedido.Headers[FirmaDeWebhook.CabeceraEvento] != FirmaDeWebhook.EventoPagoAcreditado)
        {
            return Problema(StatusCodes.Status400BadRequest,
                $"Solo se acepta el evento {FirmaDeWebhook.EventoPagoAcreditado}");
        }

        PagoAcreditado? pago = Interpretar(cuerpo, out string? error);
        if (pago is null)
        {
            return Problema(StatusCodes.Status400BadRequest, error!);
        }

        return await RegistrarAsync(pago, ventas, log);
    }

    private static async Task<IResult> RegistrarAsync(PagoAcreditado pago, ServicioDeVentas ventas, ILogger log)
    {
        try
        {
            ResultadoDeVenta venta = await ventas.RegistrarVentaAsync(pago);
            log.LogInformation("Pago {IdPago} acreditado: venta {IdVenta} ({Tipo})", pago.IdPago, venta.IdVenta,
                venta.Nueva ? "nueva" : "repetida");
            return Results.Ok(new { idVenta = venta.IdVenta, nueva = venta.Nueva });
        }
        catch (RecursoInexistenteException inexistente)
        {
            return Problema(StatusCodes.Status404NotFound, inexistente.Message);
        }
        catch (AccesoDenegadoException denegado)
        {
            return Problema(StatusCodes.Status403Forbidden, denegado.Message);
        }
        catch (DominioException regla)
        {
            log.LogWarning("El pago {IdPago} no genera venta: {Motivo}", pago.IdPago, regla.Message);
            return Problema(StatusCodes.Status409Conflict, regla.Message);
        }
        catch (DbException baseCaida)
        {
            log.LogError(baseCaida, "No se pudo registrar la venta del pago {IdPago}", pago.IdPago);
            return Problema(StatusCodes.Status503ServiceUnavailable, "La base de datos no está disponible");
        }
    }

    // Null si el cuerpo supera el tope: Kestrel corta la lectura sin cargarlo entero en memoria.
    private static async Task<byte[]?> LeerCuerpoAsync(HttpRequest pedido, CancellationToken token)
    {
        IHttpMaxRequestBodySizeFeature? limite = pedido.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limite is { IsReadOnly: false })
        {
            limite.MaxRequestBodySize = TamañoMaximoDelCuerpo;
        }

        try
        {
            using MemoryStream copia = new();
            await pedido.Body.CopyToAsync(copia, token);
            return copia.ToArray();
        }
        catch (BadHttpRequestException demasiadoGrande)
            when (demasiadoGrande.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }
    }

    private static PagoAcreditado? Interpretar(byte[] cuerpo, out string? error)
    {
        AvisoRecibido? aviso;
        try
        {
            aviso = JsonSerializer.Deserialize<AvisoRecibido>(cuerpo, Formato);
        }
        catch (JsonException)
        {
            aviso = null;
        }

        error = aviso switch
        {
            null => "El cuerpo no es un aviso de pago válido",
            { IdPago: var idPago } when idPago == Guid.Empty => "Falta idPago",
            { IdReserva: var idReserva } when idReserva == Guid.Empty => "Falta idReserva",
            { Usuario: var usuario } when string.IsNullOrWhiteSpace(usuario) => "Falta usuario",
            { Importe: <= 0 } => "El importe debe ser mayor a cero",
            _ => null
        };
        if (error is not null)
        {
            return null;
        }

        string? urlComprobante = string.IsNullOrWhiteSpace(aviso!.UrlWebhookComprobante)
            ? null
            : aviso.UrlWebhookComprobante.Trim();
        return new PagoAcreditado(aviso.IdPago, aviso.IdReserva, aviso.Usuario!.Trim(), aviso.Importe,
            aviso.AcreditadoEn ?? DateTime.UtcNow, urlComprobante);
    }

    private static IResult Problema(int estado, string detalle) => Results.Problem(detalle, statusCode: estado);

    // Cuerpo del aviso tal como lo manda SGP (camelCase). Si falta la fecha se toma la de llegada.
    private sealed record AvisoRecibido(Guid IdPago, Guid IdReserva, string? Usuario, decimal Importe,
        DateTime? AcreditadoEn, string? UrlWebhookComprobante);
}
