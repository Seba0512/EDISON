using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Repositorios;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// La API REST completa (§8.2) levantada en proceso: JWT, controllers, ProblemDetails y el
// procesador en segundo plano. Solo se reemplazan la base y el servidor principal por dobles.
internal static class ApiDePagosTests
{
    private const string ClaveJwt = "clave_de_pruebas_de_al_menos_32_caracteres!";
    private const string Usuario = "juan";

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("A01 sin token o con un token inválido responde 401", TokenInvalido);
        yield return new("A02 pagar: 202 + Location, después Acreditado", PagoAcreditado);
        yield return new("A03 tarjeta 0000: Rechazado, reserva liberada y visible en la reserva", PagoRechazado);
        yield return new("A04 errores de dominio y de SP como ProblemDetails 400/403/404/409/503", Errores);
        yield return new("A05 un pago ajeno da 403 y la lista solo trae los propios", PagosAjenos);
        yield return new("A06 un error interno responde 500 sin detalles", ErrorInterno);
        yield return new("A07 un acreditado se avisa solo a SP y el GET muestra notificado", AvisoAutomatico);
        yield return new("A08 PAGOS_NOTIFICAR=false: sin aviso hasta POST /notificaciones", AvisoManual);
        yield return new("A09 reenviar un pago no acreditado da 409 y uno ajeno 403", ReenvioInvalido);
        yield return new("A10 urlWebhook fuera de la lista blanca da 400", UrlWebhookInvalida);
    }

    private static async Task TokenInvalido()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        Exigir((await cliente.GetAsync("/api/pagos")).StatusCode == HttpStatusCode.Unauthorized, "Sin token");

        string[] invalidos =
        {
            Token(Usuario, d => d.SigningCredentials = Firma("otra_clave_de_al_menos_32_caracteres_xxxx")),
            Token(Usuario, d => d.Audience = "otra-audiencia"),
            Token(Usuario, d => d.Issuer = "otro-emisor"),
            Token(Usuario, d => (d.NotBefore, d.Expires) = (DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1))),
            Token(Usuario) + "x"
        };
        foreach (string token in invalidos)
        {
            HttpResponseMessage respuesta = await Pedir(cliente, HttpMethod.Get, "/api/pagos", token);
            Exigir(respuesta.StatusCode == HttpStatusCode.Unauthorized, "Un token inválido da 401");
        }
    }

    private static async Task PagoAcreditado()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        Guid reserva = Guid.NewGuid();

        HttpResponseMessage respuesta = await Pagar(cliente, reserva, "4111111111111111");
        JsonElement registrado = await Leer(respuesta);
        Exigir(respuesta.StatusCode == HttpStatusCode.Accepted, "Responde 202");
        string id = registrado.GetProperty("id").GetString()!;
        Exigir(respuesta.Headers.Location?.OriginalString == $"/api/pagos/{id}", "Location relativa al pago");
        Exigir(registrado.GetProperty("estado").GetString() == "Pendiente"
            && registrado.GetProperty("importe").GetDecimal() == 52000, "Pendiente por el precio de SP");

        JsonElement pago = await EsperarEstadoAsync(cliente, id, "Acreditado");
        Exigir(pago.GetProperty("usuario").GetString() == Usuario
            && pago.GetProperty("modelo").GetString() == "Model Y"
            && pago.GetProperty("idReserva").GetGuid() == reserva
            && pago.GetProperty("tarjetaUltimos4").GetString() == "1111"
            && pago.GetProperty("procesado").ValueKind == JsonValueKind.String, "Contrato de GET /api/pagos/{id}");
        Exigir(!pago.GetRawText().Contains("4111111111111111"), "El número completo no sale nunca");
    }

    private static async Task PagoRechazado()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        Guid reserva = Guid.NewGuid();
        string id = (await Leer(await Pagar(cliente, reserva, "4111111111110000"))).GetProperty("id").GetString()!;

        JsonElement pago = await EsperarEstadoAsync(cliente, id, "Rechazado");
        Exigir(pago.GetProperty("motivoRechazo").GetString() == "Fondos insuficientes", "Informa el motivo");
        await EsperarAsync(() => api.Reservas.Liberados.Contains(Guid.Parse(id)));
        JsonElement deLaReserva = await Leer(await Pedir(cliente, HttpMethod.Get, $"/api/reservas/{reserva}/pagos"));
        Exigir(deLaReserva.GetArrayLength() == 1 && deLaReserva[0].GetProperty("id").GetString() == id,
            "Aparece en los pagos de la reserva");
        HttpResponseMessage otroIntento = await Pagar(cliente, reserva, "4111111111111111");
        Exigir(otroIntento.StatusCode == HttpStatusCode.Accepted, "Después del rechazo se puede volver a pagar");
    }

    private static async Task Errores()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        await ExigirProblema(await Pagar(cliente, Guid.NewGuid(), "1234"), HttpStatusCode.BadRequest);
        HttpResponseMessage malFormado = await Pedir(cliente, HttpMethod.Post, "/api/pagos",
            contenido: new StringContent("{\"idReserva\":\"no-es-guid\"}", Encoding.UTF8, "application/json"));
        Exigir(malFormado.StatusCode == HttpStatusCode.BadRequest, "Un JSON inválido da 400");

        (Exception Error, HttpStatusCode Estado)[] casos =
        {
            (new AccesoDenegadoException("Solo se pueden pagar las reservas propias"), HttpStatusCode.Forbidden),
            (new RecursoInexistenteException("No existe la reserva"), HttpStatusCode.NotFound),
            (new DominioException("La reserva ya tiene un pago en curso"), HttpStatusCode.Conflict),
            (new PrincipalNoDisponibleException("El servidor principal no está disponible", new TimeoutException()),
                HttpStatusCode.ServiceUnavailable)
        };
        foreach ((Exception error, HttpStatusCode estado) in casos)
        {
            api.Reservas.AlReservar = _ => throw error;
            JsonElement problema = await ExigirProblema(await Pagar(cliente, Guid.NewGuid(), "4111111111111111"), estado);
            Exigir(problema.GetProperty("detail").GetString() == error.Message, "El detalle es el mensaje de SP");
        }
    }

    private static async Task PagosAjenos()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        string id = (await Leer(await Pagar(cliente, Guid.NewGuid(), "4111111111111111"))).GetProperty("id").GetString()!;
        string tokenDeOtro = Token("andres");

        await ExigirProblema(await Pedir(cliente, HttpMethod.Get, $"/api/pagos/{id}", tokenDeOtro), HttpStatusCode.Forbidden);
        await ExigirProblema(await Pedir(cliente, HttpMethod.Get, $"/api/pagos/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        JsonElement deOtro = await Leer(await Pedir(cliente, HttpMethod.Get, "/api/pagos", tokenDeOtro));
        JsonElement propios = await Leer(await Pedir(cliente, HttpMethod.Get, "/api/pagos"));
        Exigir(deOtro.GetArrayLength() == 0 && propios.GetArrayLength() == 1, "Cada uno ve solo los suyos");
    }

    private static async Task ErrorInterno()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        api.Reservas.AlReservar = _ => throw new InvalidOperationException("detalle interno secreto");
        HttpResponseMessage respuesta = await Pagar(cliente, Guid.NewGuid(), "4111111111111111");
        JsonElement problema = await ExigirProblema(respuesta, HttpStatusCode.InternalServerError);
        Exigir(!problema.GetRawText().Contains("secreto"), "No filtra el detalle interno");
    }

    private static async Task AvisoAutomatico()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        string id = (await Leer(await Pagar(cliente, Guid.NewGuid(), "4111111111111111"))).GetProperty("id").GetString()!;

        await EsperarAsync(async () => (await Leer(await Pedir(cliente, HttpMethod.Get, $"/api/pagos/{id}")))
            .GetProperty("notificado").ValueKind == JsonValueKind.String);
        Exigir(api.Webhook.Recibidos.Single().IdPago == Guid.Parse(id), "SP recibe un solo aviso de ese pago");
    }

    private static async Task AvisoManual()
    {
        await using FabricaDeApi api = new(notificar: false);
        HttpClient cliente = api.CreateClient();
        string id = (await Leer(await Pagar(cliente, Guid.NewGuid(), "4111111111111111"))).GetProperty("id").GetString()!;
        JsonElement acreditado = await EsperarEstadoAsync(cliente, id, "Acreditado");
        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        Exigir(api.Webhook.Recibidos.IsEmpty && acreditado.GetProperty("notificado").ValueKind == JsonValueKind.Null,
            "Se acredita pero no se avisa");

        for (int vez = 1; vez <= 2; vez++)
        {
            HttpResponseMessage respuesta = await Pedir(cliente, HttpMethod.Post, $"/api/pagos/{id}/notificaciones");
            Exigir(respuesta.StatusCode == HttpStatusCode.Accepted
                && respuesta.Headers.Location?.OriginalString == $"/api/pagos/{id}", "Responde 202 con el pago");
            int esperados = vez;
            await EsperarAsync(() => api.Webhook.Recibidos.Count == esperados);
        }
    }

    private static async Task ReenvioInvalido()
    {
        await using FabricaDeApi api = new();
        HttpClient cliente = api.CreateClient();
        string rechazado = (await Leer(await Pagar(cliente, Guid.NewGuid(), "4111111111110000"))).GetProperty("id").GetString()!;
        await EsperarEstadoAsync(cliente, rechazado, "Rechazado");
        await ExigirProblema(await Pedir(cliente, HttpMethod.Post, $"/api/pagos/{rechazado}/notificaciones"),
            HttpStatusCode.Conflict);
        await ExigirProblema(await Pedir(cliente, HttpMethod.Post, $"/api/pagos/{rechazado}/notificaciones",
            Token("andres")), HttpStatusCode.Forbidden);
        await ExigirProblema(await Pedir(cliente, HttpMethod.Post, $"/api/pagos/{Guid.NewGuid()}/notificaciones"),
            HttpStatusCode.NotFound);
    }

    private static async Task UrlWebhookInvalida()
    {
        await using FabricaDeApi api = new(hostsPermitidos: "webhook.site,web");
        HttpClient cliente = api.CreateClient();
        foreach (string url in new[] { "ftp://webhook.site/x", "http://mysql:3306", "http://servidor:5002/webhooks/pagos" })
        {
            await ExigirProblema(await Pagar(cliente, Guid.NewGuid(), "4111111111111111", url), HttpStatusCode.BadRequest);
        }

        Exigir(api.Reservas.Reservadas.IsEmpty, "Nada llega a SP");
        HttpResponseMessage valida = await Pagar(cliente, Guid.NewGuid(), "4111111111111111", "https://webhook.site/abc");
        Exigir(valida.StatusCode == HttpStatusCode.Accepted, "Un host de la lista se acepta");
    }

    private static Task<HttpResponseMessage> Pagar(HttpClient cliente, Guid reserva, string tarjeta,
        string? urlWebhook = null)
    {
        return Pedir(cliente, HttpMethod.Post, "/api/pagos",
            contenido: JsonContent.Create(new { idReserva = reserva, tarjeta, urlWebhook }));
    }

    private static async Task<HttpResponseMessage> Pedir(HttpClient cliente, HttpMethod metodo, string ruta,
        string? token = null, HttpContent? contenido = null)
    {
        using HttpRequestMessage pedido = new(metodo, ruta) { Content = contenido };
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Token(Usuario));
        return await cliente.SendAsync(pedido);
    }

    private static async Task<JsonElement> EsperarEstadoAsync(HttpClient cliente, string id, string estado)
    {
        JsonElement pago = default;
        await EsperarAsync(async () =>
        {
            pago = await Leer(await Pedir(cliente, HttpMethod.Get, $"/api/pagos/{id}"));
            return pago.GetProperty("estado").GetString() == estado;
        });
        return pago;
    }

    private static async Task<JsonElement> ExigirProblema(HttpResponseMessage respuesta, HttpStatusCode estado)
    {
        Exigir(respuesta.StatusCode == estado, $"Se esperaba {(int)estado} y llegó {(int)respuesta.StatusCode}");
        Exigir(respuesta.Content.Headers.ContentType?.MediaType == "application/problem+json",
            "Los errores son ProblemDetails");
        JsonElement problema = await Leer(respuesta);
        Exigir(problema.GetProperty("status").GetInt32() == (int)estado, "El cuerpo repite el código");
        return problema;
    }

    private static async Task<JsonElement> Leer(HttpResponseMessage respuesta)
    {
        return JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    // Mismo formato que emite el servidor web (§13.7): sub, issuer edison, audience edison-web.
    private static string Token(string usuario, Action<SecurityTokenDescriptor>? cambio = null)
    {
        SecurityTokenDescriptor descriptor = new()
        {
            Subject = new ClaimsIdentity(new[] { new Claim(JwtRegisteredClaimNames.Sub, usuario) }),
            Issuer = "edison",
            Audience = "edison-web",
            Expires = DateTime.UtcNow.AddMinutes(60),
            SigningCredentials = Firma(ClaveJwt)
        };
        cambio?.Invoke(descriptor);
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static SigningCredentials Firma(string clave)
    {
        return new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(clave)),
            SecurityAlgorithms.HmacSha256);
    }

    // Levanta el Program real del SGP con la configuración por variables de entorno y cambia solo
    // la base y el servidor principal. Sin espera de la base: no hay MySQL.
    private sealed class FabricaDeApi : WebApplicationFactory<Program>
    {
        public RepositorioEnMemoria Repositorio { get; } = new();

        public ReservasRemotasFalsas Reservas { get; } = new();

        public WebhookFalso Webhook { get; } = new();

        // La configuración se lee de variables de entorno al arrancar Program, como en Docker.
        public FabricaDeApi(bool notificar = true, string hostsPermitidos = "")
        {
            Environment.SetEnvironmentVariable("JWT_CLAVE", ClaveJwt);
            Environment.SetEnvironmentVariable("WEBHOOK_SECRETO", "secreto_del_webhook_de_pruebas");
            Environment.SetEnvironmentVariable("PAGOS_DEMORA_SEGUNDOS", "0");
            Environment.SetEnvironmentVariable("PAGOS_NOTIFICAR", notificar ? "true" : "false");
            Environment.SetEnvironmentVariable("COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS", hostsPermitidos);
        }

        protected override void ConfigureWebHost(IWebHostBuilder constructor)
        {
            constructor.ConfigureTestServices(servicios =>
            {
                servicios.RemoveAll<IRepositorioDePagos>();
                servicios.AddSingleton<IRepositorioDePagos>(Repositorio);
                servicios.RemoveAll<IRepositorioDeNotificaciones>();
                servicios.AddSingleton<IRepositorioDeNotificaciones>(Repositorio);
                servicios.RemoveAll<IWebhookDelPrincipal>();
                servicios.AddSingleton<IWebhookDelPrincipal>(Webhook);
                servicios.RemoveAll<IReservasRemotas>();
                servicios.AddSingleton<IReservasRemotas>(Reservas);
                ServiceDescriptor espera = servicios.Single(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(EsperaDeLaBaseDeDatos));
                servicios.Remove(espera);
            });
        }
    }
}
