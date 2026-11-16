using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Contratos.Webhooks;
using ServidorDePagos.Aplicacion;

namespace ServidorDePagos.Infraestructura;

// POST firmado al webhook de pagos del servidor principal (§8.3, §13.5). La firma se calcula sobre
// los mismos bytes que se envían: SP la verifica sobre el cuerpo crudo antes de deserializar.
public sealed class WebhookDelPrincipal : IWebhookDelPrincipal
{
    public const string NombreDelCliente = "webhook-principal";
    private const int LargoMaximoDelDetalle = 200;

    private static readonly JsonSerializerOptions Formato = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _clientes;
    private readonly FirmaDeWebhook _firma;
    private readonly Uri _destino;

    public WebhookDelPrincipal(IHttpClientFactory clientes, FirmaDeWebhook firma, Uri destino)
    {
        _clientes = clientes;
        _firma = firma;
        _destino = destino;
    }

    public async Task<ResultadoDeEntrega> EnviarAsync(AvisoDePagoAcreditado aviso, CancellationToken token)
    {
        using HttpRequestMessage mensaje = ArmarMensaje(aviso);
        try
        {
            using HttpResponseMessage respuesta = await _clientes.CreateClient(NombreDelCliente).SendAsync(mensaje, token);
            return await ClasificarAsync(respuesta, token);
        }
        catch (HttpRequestException error)
        {
            return ResultadoDeEntrega.FallaTransitoria($"Sin conexión con el servidor principal: {error.Message}");
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            return ResultadoDeEntrega.FallaTransitoria("El servidor principal no respondió a tiempo");
        }
    }

    // X-Edison-Entrega cambia en cada intento: solo sirve para cruzar logs de las dos puntas.
    private HttpRequestMessage ArmarMensaje(AvisoDePagoAcreditado aviso)
    {
        byte[] cuerpo = JsonSerializer.SerializeToUtf8Bytes(aviso, Formato);
        HttpRequestMessage mensaje = new(HttpMethod.Post, _destino) { Content = new ByteArrayContent(cuerpo) };
        mensaje.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        mensaje.Headers.Add(FirmaDeWebhook.CabeceraFirma, _firma.Firmar(cuerpo));
        mensaje.Headers.Add(FirmaDeWebhook.CabeceraEvento, FirmaDeWebhook.EventoPagoAcreditado);
        mensaje.Headers.Add(FirmaDeWebhook.CabeceraEntrega, Guid.NewGuid().ToString());
        return mensaje;
    }

    // 2xx: venta registrada (nueva o repetida). 408, 429 y 5xx: SP ocupado o caído, se reintenta.
    // El resto de los 4xx (401 firma, 409 regla de SP): reintentar daría lo mismo.
    private static async Task<ResultadoDeEntrega> ClasificarAsync(HttpResponseMessage respuesta, CancellationToken token)
    {
        if (respuesta.IsSuccessStatusCode)
        {
            return ResultadoDeEntrega.Exito();
        }

        string detalle = $"HTTP {(int)respuesta.StatusCode}: {await LeerDetalleAsync(respuesta, token)}";
        return EsTransitorio(respuesta.StatusCode)
            ? ResultadoDeEntrega.FallaTransitoria(detalle)
            : ResultadoDeEntrega.Rechazo(detalle);
    }

    private static bool EsTransitorio(HttpStatusCode codigo)
    {
        return codigo is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || (int)codigo >= (int)HttpStatusCode.InternalServerError;
    }

    private static async Task<string> LeerDetalleAsync(HttpResponseMessage respuesta, CancellationToken token)
    {
        string cuerpo = await respuesta.Content.ReadAsStringAsync(token);
        return cuerpo.Length <= LargoMaximoDelDetalle ? cuerpo : cuerpo[..LargoMaximoDelDetalle];
    }
}
