using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// SGP4: aviso de los pagos acreditados al servidor principal, con reintentos, descarte, reenvío
// manual y PAGOS_NOTIFICAR, contra una base y un webhook simulados.
internal static class NotificacionesTests
{
    private static readonly PoliticaDeReintentos ReintentosRapidos =
        new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(400));

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("N01 la espera entre intentos es exponencial con tope", EsperaExponencial);
        yield return new("N02 el aviso lleva lo que pide la §8.3 y el importe sin ceros de más", ContenidoDelAviso);
        yield return new("N03 acreditar deja un aviso que se entrega y queda notificado", EntregaAlAcreditar);
        yield return new("N04 una falla transitoria se reprograma con más espera", FallaTransitoria);
        yield return new("N05 un rechazo de SP (401/409) no se reintenta", RechazoNoSeReintenta);
        yield return new("N06 el reenvío manual exige un pago acreditado y vuelve a avisar", ReenvioManual);
        yield return new("N07 con PAGOS_NOTIFICAR=false solo sale lo pedido a mano", NotificacionApagada);
        yield return new("N08 el notificador automático reintenta hasta entregar", NotificadorReintenta);
    }

    private static Task EsperaExponencial()
    {
        PoliticaDeReintentos politica = PoliticaDeReintentos.PorDefecto;
        int[] segundos = Enumerable.Range(1, 7).Select(intento => (int)politica.EsperaTras(intento).TotalSeconds).ToArray();
        Exigir(segundos.SequenceEqual(new[] { 2, 4, 8, 16, 32, 60, 60 }), $"Esperas: {string.Join(",", segundos)}");
        return Task.CompletedTask;
    }

    private static async Task ContenidoDelAviso()
    {
        Pago pago = PagoTests.Nuevo();
        await Excepcion<DominioException>(() => AvisoDePagoAcreditado.De(pago));
        Pago acreditado = Pago.Restaurar(pago.TomarLectura() with
        {
            Importe = 52000.00m, Estado = EstadoDePago.Acreditado, Procesado = DateTime.UtcNow
        });

        string json = JsonSerializer.Serialize(AvisoDePagoAcreditado.De(acreditado), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        JsonElement aviso = JsonDocument.Parse(json).RootElement;
        Exigir(aviso.GetProperty("idPago").GetGuid() == acreditado.Id
            && aviso.GetProperty("idReserva").GetGuid() == acreditado.IdReserva
            && aviso.GetProperty("usuario").GetString() == "juan"
            && aviso.GetProperty("urlWebhookComprobante").GetString() == acreditado.UrlWebhook
            && aviso.GetProperty("acreditadoEn").GetString()!.EndsWith('Z'), $"Campos de la §8.3: {json}");
        Exigir(json.Contains("\"importe\":52000,"), $"El importe sale como 52000: {json}");
    }

    private static async Task EntregaAlAcreditar()
    {
        Escenario escenario = new();
        Pago pago = await escenario.AcreditarAsync();
        Exigir(escenario.Base.AvisoDe(pago.Id) is { Enviado: null, Intentos: 0 }, "Acreditar deja el aviso pendiente");

        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);

        Exigir(escenario.Webhook.Recibidos.Single().IdPago == pago.Id, "Se avisa una vez");
        Pago leido = (await escenario.Base.BuscarAsync(pago.Id))!;
        Exigir(leido.Notificado is not null, "El pago queda notificado");
        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);
        Exigir(escenario.Webhook.Recibidos.Count == 1, "Un aviso entregado no se repite");
    }

    private static async Task FallaTransitoria()
    {
        Escenario escenario = new(PoliticaDeReintentos.PorDefecto);
        Pago pago = await escenario.AcreditarAsync();
        escenario.Webhook.Responder(ResultadoDeEntrega.FallaTransitoria("HTTP 503"), ResultadoDeEntrega.FallaTransitoria("HTTP 503"));
        DateTime antes = DateTime.UtcNow;

        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);
        RepositorioEnMemoria.Aviso primero = escenario.Base.AvisoDe(pago.Id)!;
        Exigir(primero.Intentos == 1 && primero.Error == "HTTP 503" && primero.Enviado is null
            && primero.ProximoEnvio >= antes.AddSeconds(2) && primero.ProximoEnvio <= DateTime.UtcNow.AddSeconds(2),
            "Primer reintento a los 2 s");

        await escenario.Servicio.EntregarAsync(pago.Id, CancellationToken.None);
        RepositorioEnMemoria.Aviso segundo = escenario.Base.AvisoDe(pago.Id)!;
        Exigir(segundo.Intentos == 2 && segundo.ProximoEnvio >= antes.AddSeconds(4), "Segundo reintento a los 4 s");
    }

    private static async Task RechazoNoSeReintenta()
    {
        Escenario escenario = new();
        Pago pago = await escenario.AcreditarAsync();
        escenario.Webhook.Responder(ResultadoDeEntrega.Rechazo("HTTP 401: firma inválida"));

        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);
        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);

        RepositorioEnMemoria.Aviso aviso = escenario.Base.AvisoDe(pago.Id)!;
        Exigir(escenario.Webhook.Recibidos.Count == 1 && aviso.ProximoEnvio is null && aviso.Enviado is null
            && aviso.Error == "HTTP 401: firma inválida", "Queda descartado, con el motivo, sin reintentos");
    }

    private static async Task ReenvioManual()
    {
        Escenario escenario = new();
        Pago rechazado = await escenario.ResolverAsync("4111111111110000");
        await Excepcion<DominioException>(() => escenario.Servicio.ReenviarAsync(rechazado, CancellationToken.None));

        Pago pago = await escenario.AcreditarAsync();
        await escenario.Servicio.EntregarVencidasAsync(CancellationToken.None);
        await escenario.Servicio.ReenviarAsync((await escenario.Base.BuscarAsync(pago.Id))!, CancellationToken.None);

        Exigir(escenario.Base.AvisoDe(pago.Id) is { Enviado: null, Intentos: 0 }, "Vuelve a quedar pendiente");
        Exigir((await escenario.Cola.TomarAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Single() == pago.Id,
            "Queda pedido para enviar ya");
        await escenario.Servicio.EntregarAsync(pago.Id, CancellationToken.None);
        Exigir(escenario.Webhook.Recibidos.Count(aviso => aviso.IdPago == pago.Id) == 2,
            "Se avisa otra vez (SP responde nueva:false)");
    }

    private static async Task NotificacionApagada()
    {
        Escenario escenario = new();
        NotificadorDePagos notificador = escenario.NuevoNotificador(automatico: false);
        await notificador.StartAsync(CancellationToken.None);
        try
        {
            Pago pago = await escenario.AcreditarAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(1500));
            Exigir(escenario.Webhook.Recibidos.IsEmpty, "Apagado no avisa solo");

            await escenario.Servicio.ReenviarAsync(pago, CancellationToken.None);
            await EsperarAsync(() => escenario.Base.AvisoDe(pago.Id)?.Enviado is not null);
        }
        finally
        {
            await notificador.StopAsync(CancellationToken.None);
        }
    }

    private static async Task NotificadorReintenta()
    {
        Escenario escenario = new();
        escenario.Webhook.Responder(ResultadoDeEntrega.FallaTransitoria("caído"), ResultadoDeEntrega.FallaTransitoria("caído"));
        NotificadorDePagos notificador = escenario.NuevoNotificador(automatico: true);
        await notificador.StartAsync(CancellationToken.None);
        try
        {
            Pago pago = await escenario.AcreditarAsync();
            await EsperarAsync(() => escenario.Base.AvisoDe(pago.Id)?.Enviado is not null);
            Exigir(escenario.Webhook.Recibidos.Count == 3, "Dos fallas y una entrega");
        }
        finally
        {
            await notificador.StopAsync(CancellationToken.None);
        }
    }

    private sealed class Escenario
    {
        public RepositorioEnMemoria Base { get; } = new();
        public WebhookFalso Webhook { get; } = new();
        public ColaDeNotificaciones Cola { get; } = new();
        public ServicioDeNotificaciones Servicio { get; }

        public Escenario() : this(ReintentosRapidos)
        {
        }

        public Escenario(PoliticaDeReintentos reintentos)
        {
            Servicio = new ServicioDeNotificaciones(Base, Base, Webhook, Cola, reintentos,
                NullLogger<ServicioDeNotificaciones>.Instance);
        }

        public Task<Pago> AcreditarAsync()
        {
            return ResolverAsync("4111111111111111");
        }

        public async Task<Pago> ResolverAsync(string tarjeta)
        {
            Pago pago = PagoTests.Nuevo(tarjeta);
            await Base.AgregarAsync(pago);
            pago.Resolver(new AprobacionPorTarjeta());
            await Base.GuardarResolucionAsync(pago);
            return pago;
        }

        public NotificadorDePagos NuevoNotificador(bool automatico)
        {
            return new NotificadorDePagos(Servicio, Cola, automatico, NullLogger<NotificadorDePagos>.Instance);
        }
    }
}
