using System.Net;
using System.Text;
using System.Text.Json;
using Contratos.Webhooks;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// El POST firmado al webhook de SP (§8.3) contra un HttpMessageHandler falso: cabeceras, firma
// verificable con la misma clase que usa SP y clasificación de cada respuesta.
internal static class WebhookDelPrincipalTests
{
    private const string Secreto = "secreto_compartido_de_pruebas";
    private static readonly Uri Destino = new("http://servidor:5002/webhooks/pagos");

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("W01 POST firmado sobre el cuerpo crudo con las cabeceras de la §8.3", MensajeFirmado);
        yield return new("W02 cada intento lleva un X-Edison-Entrega distinto", EntregaDistinta);
        yield return new("W03 2xx entregada; 401, 404 y 409 rechazo; 408, 429 y 5xx reintento", Clasificacion);
        yield return new("W04 sin conexión o sin respuesta a tiempo se reintenta", SinConexion);
    }

    private static async Task MensajeFirmado()
    {
        ManejadorFalso manejador = new(_ => new HttpResponseMessage(HttpStatusCode.OK));
        AvisoDePagoAcreditado aviso = new(Guid.NewGuid(), Guid.NewGuid(), "juan", 52000,
            new DateTime(2026, 11, 20, 15, 4, 5, DateTimeKind.Utc), null);

        ResultadoDeEntrega resultado = await Webhook(manejador).EnviarAsync(aviso, CancellationToken.None);

        Enviado enviado = manejador.Enviados.Single();
        Exigir(resultado.Entregada && enviado.Metodo == HttpMethod.Post && enviado.Destino == Destino, "POST al webhook de SP");
        Exigir(enviado.Cabeceras[FirmaDeWebhook.CabeceraEvento] == "pago.acreditado"
            && Guid.TryParse(enviado.Cabeceras[FirmaDeWebhook.CabeceraEntrega], out _)
            && enviado.TipoDeContenido == "application/json", "Cabeceras de evento, entrega y tipo");
        Exigir(new FirmaDeWebhook(Secreto).EsValida(enviado.Cuerpo, enviado.Cabeceras[FirmaDeWebhook.CabeceraFirma]),
            "SP puede verificar la firma sobre los bytes recibidos");
        string json = Encoding.UTF8.GetString(enviado.Cuerpo);
        JsonElement cuerpo = JsonDocument.Parse(json).RootElement;
        Exigir(cuerpo.GetProperty("idPago").GetGuid() == aviso.IdPago && cuerpo.GetProperty("importe").GetInt64() == 52000
            && cuerpo.GetProperty("acreditadoEn").GetString() == "2026-11-20T15:04:05Z"
            && cuerpo.GetProperty("urlWebhookComprobante").ValueKind == JsonValueKind.Null, $"Cuerpo camelCase: {json}");
    }

    private static async Task EntregaDistinta()
    {
        ManejadorFalso manejador = new(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        WebhookDelPrincipal webhook = Webhook(manejador);
        await webhook.EnviarAsync(Aviso(), CancellationToken.None);
        await webhook.EnviarAsync(Aviso(), CancellationToken.None);
        Exigir(manejador.Enviados.Select(e => e.Cabeceras[FirmaDeWebhook.CabeceraEntrega]).Distinct().Count() == 2,
            "Un id de entrega por intento");
    }

    private static async Task Clasificacion()
    {
        HttpStatusCode[] entregadas = { HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NoContent };
        HttpStatusCode[] rechazos = { HttpStatusCode.Unauthorized, HttpStatusCode.NotFound, HttpStatusCode.Conflict };
        HttpStatusCode[] transitorias =
        {
            HttpStatusCode.RequestTimeout, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError,
            HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable
        };
        foreach (HttpStatusCode codigo in entregadas.Concat(rechazos).Concat(transitorias))
        {
            ResultadoDeEntrega resultado = await Responder(codigo);
            bool esperado = entregadas.Contains(codigo) ? resultado.Entregada
                : rechazos.Contains(codigo) ? !resultado.Entregada && !resultado.Reintentable
                : !resultado.Entregada && resultado.Reintentable;
            Exigir(esperado, $"{(int)codigo} mal clasificado");
        }

        ResultadoDeEntrega conDetalle = await Responder(HttpStatusCode.Conflict, "{\"detail\":\"La reserva no está confirmada\"}");
        Exigir(conDetalle.Detalle.StartsWith("HTTP 409") && conDetalle.Detalle.Contains("no está confirmada"),
            "El detalle de SP queda para el log");
    }

    private static async Task SinConexion()
    {
        ResultadoDeEntrega caido = await Webhook(new ManejadorFalso(_ => throw new HttpRequestException("Connection refused")))
            .EnviarAsync(Aviso(), CancellationToken.None);
        ResultadoDeEntrega lento = await Webhook(new ManejadorFalso(_ => throw new TaskCanceledException("timeout")))
            .EnviarAsync(Aviso(), CancellationToken.None);
        Exigir(caido.Reintentable && !caido.Entregada && lento.Reintentable && !lento.Entregada,
            "Sin conexión o timeout se reintenta");
    }

    private static Task<ResultadoDeEntrega> Responder(HttpStatusCode codigo, string cuerpo = "")
    {
        ManejadorFalso manejador = new(_ => new HttpResponseMessage(codigo) { Content = new StringContent(cuerpo) });
        return Webhook(manejador).EnviarAsync(Aviso(), CancellationToken.None);
    }

    private static AvisoDePagoAcreditado Aviso()
    {
        return new AvisoDePagoAcreditado(Guid.NewGuid(), Guid.NewGuid(), "juan", 52000, DateTime.UtcNow, null);
    }

    private static WebhookDelPrincipal Webhook(ManejadorFalso manejador)
    {
        return new WebhookDelPrincipal(new FabricaDeClientes(manejador), new FirmaDeWebhook(Secreto), Destino);
    }

    private sealed record Enviado(HttpMethod Metodo, Uri? Destino, Dictionary<string, string> Cabeceras,
        string? TipoDeContenido, byte[] Cuerpo);

    private sealed class ManejadorFalso : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public ManejadorFalso(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<Enviado> Enviados { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
        {
            byte[] cuerpo = await pedido.Content!.ReadAsByteArrayAsync(token);
            Enviados.Add(new Enviado(pedido.Method, pedido.RequestUri,
                pedido.Headers.ToDictionary(cabecera => cabecera.Key, cabecera => string.Join(",", cabecera.Value)),
                pedido.Content.Headers.ContentType?.MediaType, cuerpo));
            return _responder(pedido);
        }
    }

    private sealed class FabricaDeClientes : IHttpClientFactory
    {
        private readonly HttpMessageHandler _manejador;

        public FabricaDeClientes(HttpMessageHandler manejador)
        {
            _manejador = manejador;
        }

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(_manejador, disposeHandler: false);
        }
    }
}
