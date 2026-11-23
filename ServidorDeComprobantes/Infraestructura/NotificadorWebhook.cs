using System.Net;
using System.Text;
using System.Text.Json;
using Contratos.Webhooks;
using ServidorDeComprobantes.Aplicacion;
using ServidorDeComprobantes.Dominio;

namespace ServidorDeComprobantes.Infraestructura;

// UrlGlobal ya viene validada al arrancar; la URL de cada venta se valida antes de cada envío.
internal sealed record OpcionesDeWebhook(
    Uri? UrlGlobal, PoliticaDeUrlDeWebhook Politica, bool HayListaBlanca, TimeSpan EsperaEntreIntentos);

// SC3: POST JSON del aviso del comprobante a la URL de la venta o, si no trae, a la global (§8.4).
// Cada intento tiene un tiempo máximo y no se siguen redirecciones (una 3xx podría llevar el POST a
// un host fuera de la lista blanca). Se reintenta solo lo que puede arreglarse esperando (sin
// respuesta, 408, 429 o 5xx), hasta 3 intentos; nunca indefinidamente, porque el comprobante ya
// está generado. La URL completa no se loguea: la de Discord, por ejemplo, lleva un token.
internal sealed class NotificadorWebhook : INotificadorDeComprobantes
{
    public const int Intentos = 3;
    public static readonly TimeSpan TiempoMaximoPorIntento = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan VidaDeLasConexiones = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Formato = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly OpcionesDeWebhook _opciones;
    private readonly ILogger<NotificadorWebhook> _log;

    public NotificadorWebhook(HttpClient http, OpcionesDeWebhook opciones, ILogger<NotificadorWebhook> log)
    {
        _http = http;
        _opciones = opciones;
        _log = log;
    }

    private enum Desenlace
    {
        Entregado,
        Rechazado,
        Reintentable
    }

    // Un único HttpClient para todo el servicio: crear uno por envío agotaría puertos. La vida
    // acotada de las conexiones hace que un cambio de DNS del destino se note.
    public static HttpClient CrearClienteHttp(TimeSpan tiempoMaximoPorIntento)
    {
        SocketsHttpHandler manejador = new()
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = VidaDeLasConexiones
        };
        return new HttpClient(manejador) { Timeout = tiempoMaximoPorIntento };
    }

    public async Task NotificarAsync(ComprobanteDeVenta comprobante, CancellationToken token)
    {
        Uri? destino = ElegirDestino(comprobante);
        if (destino is null)
            return;

        AvisoDeComprobante aviso = comprobante.ArmarAviso();
        string cuerpo = JsonSerializer.Serialize(aviso, Formato);
        for (int intento = 1; intento <= Intentos; intento++)
        {
            if (await IntentarAsync(new Envio(destino, aviso, cuerpo, intento), token) != Desenlace.Reintentable)
                return;

            if (intento < Intentos)
                await Task.Delay(_opciones.EsperaEntreIntentos * intento, token);
        }

        _log.LogWarning("Se abandona el aviso de la venta {IdVenta} a {Host} tras {Intentos} intentos; " +
                        "el comprobante quedó generado", aviso.IdVenta, destino.Host, Intentos);
    }

    // La URL de la venta manda sobre la global. Si la de la venta no pasa la política compartida no
    // se usa la global en su lugar: el comprador pidió otro destino y no se le avisa a un tercero.
    // Internal para probar la elección del destino sin envíos HTTP.
    internal Uri? ElegirDestino(ComprobanteDeVenta comprobante)
    {
        if (comprobante.UrlWebhook is not { } url)
            return _opciones.UrlGlobal;

        if (_opciones.Politica.EsAdmisible(url, out string motivo))
            return new Uri(url);

        _log.LogWarning("Se descarta el webhook de la venta {IdVenta}: {Motivo}", comprobante.IdVenta, motivo);
        return null;
    }

    // El cuerpo se serializa una vez y viaja con Content-Length: algunos receptores de webhooks no
    // aceptan cuerpos chunked.
    private async Task<Desenlace> IntentarAsync(Envio envio, CancellationToken token)
    {
        try
        {
            using StringContent contenido = new(envio.Cuerpo, Encoding.UTF8, "application/json");
            using HttpResponseMessage respuesta = await _http.PostAsync(envio.Destino, contenido, token);
            return Clasificar(respuesta.StatusCode, envio);
        }
        catch (HttpRequestException error)
        {
            _log.LogWarning("Intento {Intento} de aviso a {Host} sin respuesta: {Motivo}", envio.Intento,
                envio.Destino.Host, error.Message);
            return Desenlace.Reintentable;
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            _log.LogWarning("Intento {Intento} de aviso a {Host} superó los {Segundos} s", envio.Intento,
                envio.Destino.Host, _http.Timeout.TotalSeconds);
            return Desenlace.Reintentable;
        }
    }

    private Desenlace Clasificar(HttpStatusCode estado, Envio envio)
    {
        Desenlace desenlace = DesenlaceDe(estado);
        _log.Log(desenlace == Desenlace.Entregado ? LogLevel.Information : LogLevel.Warning,
            "Aviso de la venta {IdVenta} a {Host}: HTTP {Estado} en el intento {Intento} ({Desenlace})",
            envio.Aviso.IdVenta, envio.Destino.Host, (int)estado, envio.Intento, desenlace);
        return desenlace;
    }

    // Una 3xx no se sigue y una 4xx no se arregla repitiendo el mismo pedido.
    private static Desenlace DesenlaceDe(HttpStatusCode estado)
    {
        int codigo = (int)estado;
        if (codigo is >= 200 and < 300)
            return Desenlace.Entregado;

        bool transitorio = estado is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                           || codigo >= 500;
        return transitorio ? Desenlace.Reintentable : Desenlace.Rechazado;
    }

    private sealed record Envio(Uri Destino, AvisoDeComprobante Aviso, string Cuerpo, int Intento);
}
