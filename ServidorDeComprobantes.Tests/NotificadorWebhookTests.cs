using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Common;
using Contratos.Eventos;
using Contratos.Webhooks;
using Microsoft.Extensions.Logging.Abstractions;
using ServidorDeComprobantes.Aplicacion;
using ServidorDeComprobantes.Dominio;
using ServidorDeComprobantes.Infraestructura;
using static ServidorDeComprobantes.Tests.Verificaciones;

namespace ServidorDeComprobantes.Tests;

// SC3 contra un endpoint HTTP local (sin internet): validación anti-SSRF con la política compartida,
// elección del destino, reintentos acotados, timeout, redirecciones no seguidas y que un fallo nunca
// impida el comprobante.
internal static class NotificadorWebhookTests
{
    private static readonly TimeSpan TimeoutCorto = TimeSpan.FromMilliseconds(400);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("W01a con lista blanca acepta el host y sus subdominios y rechaza parecidos o internos",
            DestinoConListaBlanca);
        yield return new("W01b sin lista blanca exige http/https, URL absoluta, hasta 500 caracteres y sin credenciales",
            DestinoSinListaBlanca);
        yield return new("W01c sin URL en la venta usa la global; si la de la venta es rechazada devuelve null",
            DestinoConUrlGlobal);
        yield return new("W02 sin variables SC3 queda apagado; una URL global inválida no arranca", Configuracion);
        yield return new("W03 envía el aviso a la URL de la venta con el id y el resumen", UrlDeLaVenta);
        yield return new("W04 sin URL en la venta usa la global; sin ninguna no envía nada", UrlGlobal);
        yield return new("W05 una URL de venta fuera de la lista blanca no se usa ni se cambia por la global",
            UrlRechazada);
        yield return new("W06 un 5xx se reintenta hasta 3 veces y después se abandona sin lanzar", ErrorDelServidor);
        yield return new("W07 un 4xx no se reintenta", RechazoDelCliente);
        yield return new("W08 una redirección no se sigue ni se reintenta", Redireccion);
        yield return new("W09 un destino que no responde a tiempo corta en cada intento", Timeout);
        yield return new("W10 con el webhook caído el comprobante se genera igual y avisa una sola vez",
            ComprobanteIgual);
    }

    private static Task DestinoConListaBlanca()
    {
        NotificadorWebhook notificador = Notificador(null, "discord.com");
        string subdominio = "https://ptb.discord.com/api/webhooks/1";
        string exacto = "https://discord.com/api/webhooks/1";
        Exigir(notificador.ElegirDestino(Comprobante(Venta(subdominio))) == new Uri(subdominio),
            "Subdominio del host permitido aceptado");
        Exigir(notificador.ElegirDestino(Comprobante(Venta(exacto))) == new Uri(exacto),
            "Host exacto de la lista aceptado");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("https://evildiscord.com/x"))) is null,
            "Host parecido pero distinto rechazado");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("http://mysql:3306/"))) is null,
            "Host interno fuera de la lista rechazado");
        return Task.CompletedTask;
    }

    private static Task DestinoSinListaBlanca()
    {
        NotificadorWebhook notificador = Notificador(null);
        string interno = "http://mysql:3306/";
        Exigir(notificador.ElegirDestino(Comprobante(Venta(interno))) == new Uri(interno),
            "Sin lista blanca acepta cualquier host http");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("ftp://host/x"))) is null,
            "Esquema ftp rechazado");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("/api/webhook"))) is null,
            "URL relativa rechazada");
        string demasiadoLarga = "http://host/" + new string('a', PoliticaDeUrlDeWebhook.LargoMaximo);
        Exigir(notificador.ElegirDestino(Comprobante(Venta(demasiadoLarga))) is null,
            "Más de 500 caracteres rechazada");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("http://usuario:clave@host/x"))) is null,
            "Con credenciales rechazada");
        return Task.CompletedTask;
    }

    private static Task DestinoConUrlGlobal()
    {
        Uri global = new("https://discord.com/api/webhooks/global");
        NotificadorWebhook notificador = Notificador(global, "discord.com");
        Exigir(notificador.ElegirDestino(Comprobante(Venta(null))) == global,
            "Sin URL en la venta devuelve la global");
        Exigir(notificador.ElegirDestino(Comprobante(Venta("https://evildiscord.com/x"))) is null,
            "Con URL de venta rechazada devuelve null, no la global");
        return Task.CompletedTask;
    }

    private static Task Configuracion()
    {
        ConfiguracionServidorDeComprobantes apagado = ConVariables(null, null, null);
        Exigir(apagado.Webhook is null, "Apagado por defecto");
        ConfiguracionServidorDeComprobantes prendido = ConVariables("true", "https://ptb.discord.com/x", "discord.com");
        Exigir(prendido.Webhook?.UrlGlobal == new Uri("https://ptb.discord.com/x"), "Lee la URL global");
        Exigir(prendido.Webhook?.HayListaBlanca == true, "Reconoce que hay lista blanca");
        ConfiguracionServidorDeComprobantes sinLista = ConVariables("true", "http://localhost:9/x", " , ");
        Exigir(sinLista.Webhook?.HayListaBlanca == false, "Espacios y comas no forman lista blanca");
        ConfiguracionInvalidaException error = Excepcion<ConfiguracionInvalidaException>(() =>
            ConVariables("true", "http://otro-host/x", "localhost"));
        Exigir(error.Message.Contains(ConfiguracionServidorDeComprobantes.VariableWebhookUrl), "Nombra la variable");
        Exigir(ConVariables("false", "no es una url", null).Webhook is null, "Apagado no valida la URL global");
        return Task.CompletedTask;
    }

    private static async Task UrlDeLaVenta()
    {
        await using ServidorHttpDePrueba servidor = new();
        VentaRegistrada venta = Venta(servidor.Url("/venta").ToString());
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(venta), default);
        PedidoRecibido pedido = servidor.Pedidos.Single();
        Exigir(pedido.Metodo == "POST" && pedido.Ruta == "/venta", "POST a la URL de la venta, no a la global");
        using JsonDocument cuerpo = JsonDocument.Parse(pedido.Cuerpo);
        Exigir(cuerpo.RootElement.GetProperty("idVenta").GetGuid() == venta.IdVenta, "Lleva el id de la venta");
        Exigir(cuerpo.RootElement.GetProperty("content").GetString()!.Contains("Model Y"), "Lleva el resumen");
        Exigir(cuerpo.RootElement.GetProperty("archivo").GetString()!.EndsWith($"{venta.IdVenta:D}.txt"),
            "Lleva el nombre del comprobante");
    }

    private static async Task UrlGlobal()
    {
        await using ServidorHttpDePrueba servidor = new();
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(servidor.Pedidos.Single().Ruta == "/global", "Usa la global");
        await Notificador(null).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(servidor.Pedidos.Count == 1, "Sin URL no hay envío");
    }

    private static async Task UrlRechazada()
    {
        await using ServidorHttpDePrueba servidor = new();
        VentaRegistrada venta = Venta($"http://127.0.0.1:{servidor.Puerto}/interno");
        await Notificador(servidor.Url("/global"), "localhost").NotificarAsync(Comprobante(venta), default);
        Exigir(servidor.Pedidos.IsEmpty, "127.0.0.1 no está en la lista: no se envía a nadie");
    }

    private static async Task ErrorDelServidor()
    {
        await using ServidorHttpDePrueba servidor = new() { Responder = _ => new RespuestaDePrueba(503) };
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(servidor.Pedidos.Count == NotificadorWebhook.Intentos, "Tres intentos");
    }

    private static async Task RechazoDelCliente()
    {
        await using ServidorHttpDePrueba servidor = new() { Responder = _ => new RespuestaDePrueba(400) };
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(servidor.Pedidos.Count == 1, "Un solo intento");
    }

    private static async Task Redireccion()
    {
        await using ServidorHttpDePrueba servidor = new();
        servidor.Responder = pedido => pedido.Ruta == "/global"
            ? new RespuestaDePrueba(302, Ubicacion: servidor.Url("/otro").ToString())
            : new RespuestaDePrueba(204);
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(servidor.Pedidos.Single().Ruta == "/global", "No sigue la redirección ni reintenta");
    }

    private static async Task Timeout()
    {
        await using ServidorHttpDePrueba servidor = new()
        {
            Responder = _ => new RespuestaDePrueba(204, Demora: TimeSpan.FromSeconds(3))
        };
        Stopwatch reloj = Stopwatch.StartNew();
        await Notificador(servidor.Url("/global")).NotificarAsync(Comprobante(Venta(null)), default);
        Exigir(reloj.Elapsed < TimeSpan.FromSeconds(3), $"Corta por timeout en cada intento ({reloj.Elapsed})");
        Exigir(servidor.Pedidos.Count == NotificadorWebhook.Intentos, "Reintenta tras cada timeout");
    }

    private static async Task ComprobanteIgual()
    {
        string directorio = Path.Combine(Path.GetTempPath(), $"edison-sc3-{Guid.NewGuid():N}");
        try
        {
            GeneracionDeComprobantes generacion = new(new ComprobantesDeVentaEnDisco(directorio),
                new OpcionesDeGeneracion(TimeSpan.Zero, "instancia-1"), Notificador(UrlSinServidor()));
            VentaRegistrada venta = Venta(null);
            ResultadoDeGeneracion primero = await generacion.GenerarAsync(venta, default);
            Exigir(primero.Nuevo && File.Exists(Path.Combine(directorio, primero.Archivo)), "El comprobante existe");
            await using ServidorHttpDePrueba servidor = new();
            GeneracionDeComprobantes otra = new(new ComprobantesDeVentaEnDisco(directorio),
                new OpcionesDeGeneracion(TimeSpan.Zero, "instancia-2"), Notificador(servidor.Url("/global")));
            Exigir(!(await otra.GenerarAsync(venta, default)).Nuevo, "La reentrega no regenera");
            Exigir(servidor.Pedidos.IsEmpty, "La reentrega no vuelve a avisar");
        }
        finally
        {
            Directory.Delete(directorio, recursive: true);
        }
    }

    // Un puerto que se abre y se cierra enseguida: conectarse ahí es rechazado al instante.
    private static Uri UrlSinServidor()
    {
        TcpListener escucha = new(IPAddress.Loopback, 0);
        escucha.Start();
        int puerto = ((IPEndPoint)escucha.LocalEndpoint).Port;
        escucha.Stop();
        return new Uri($"http://127.0.0.1:{puerto}/caido");
    }

    private static NotificadorWebhook Notificador(Uri? global, params string[] hosts)
        => new(NotificadorWebhook.CrearClienteHttp(TimeoutCorto),
            new OpcionesDeWebhook(global, new PoliticaDeUrlDeWebhook(hosts),
                hosts.Any(host => !string.IsNullOrWhiteSpace(host)), TimeSpan.FromMilliseconds(10)),
            NullLogger<NotificadorWebhook>.Instance);

    private static ComprobanteDeVenta Comprobante(VentaRegistrada venta)
        => ComprobanteDeVenta.Crear(venta, "instancia-1");

    private static VentaRegistrada Venta(string? urlWebhook)
        => ComprobanteDeVentaTests.Venta() with { UrlWebhook = urlWebhook };

    // Las variables son del proceso: se fijan para el caso y se restauran siempre.
    private static ConfiguracionServidorDeComprobantes ConVariables(string? habilitado, string? url, string? hosts)
    {
        (string Clave, string? Valor)[] variables =
        {
            (ConfiguracionServidorDeComprobantes.VariableWebhookHabilitado, habilitado),
            (ConfiguracionServidorDeComprobantes.VariableWebhookUrl, url),
            (ConfiguracionServidorDeComprobantes.VariableHostsPermitidos, hosts),
            ("RABBITMQ_CLAVE", "clave-de-prueba")
        };
        string?[] anteriores = variables.Select(v => Environment.GetEnvironmentVariable(v.Clave)).ToArray();
        try
        {
            foreach ((string clave, string? valor) in variables)
                Environment.SetEnvironmentVariable(clave, valor);
            return ConfiguracionServidorDeComprobantes.Cargar();
        }
        finally
        {
            for (int i = 0; i < variables.Length; i++)
                Environment.SetEnvironmentVariable(variables[i].Clave, anteriores[i]);
        }
    }
}
