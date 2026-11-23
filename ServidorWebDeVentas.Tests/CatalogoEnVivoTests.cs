using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Contratos.Eventos;
using Contratos.Mensajeria;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using static ServidorWebDeVentas.Tests.Verificaciones;

namespace ServidorWebDeVentas.Tests;

// CWP3: /ws/catalogo empuja cada cambio a todos los navegadores abiertos. Sin --rabbit se difunde
// directo desde la central; con --rabbit, el cambio sale de un evento publicado en RabbitMQ.
internal static class CatalogoEnVivoTests
{
    private const string Cambio = "{\"tipo\":\"modelo.actualizado\",\"modelo\":{\"nombre\":\"Model Y\",\"precio\":51000,\"stockTotal\":5,\"disponibles\":2}}";
    private static readonly TimeSpan EsperaMaxima = TimeSpan.FromSeconds(10);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("W01 dos navegadores reciben el mismo cambio", DosNavegadores);
        yield return new("W02 un navegador que cierra se da de baja", NavegadorQueCierra);
        yield return new("W03 200 cambios simultáneos llegan enteros a la misma conexión (trampa 13)", EnviosSimultaneos);
        yield return new("W04 sin upgrade a WebSocket responde 400", SinUpgrade);
        yield return new("W05 tras recuperar RabbitMQ se cierran los WebSockets para que recarguen el catálogo", ReconectarATodos);
    }

    public static IEnumerable<Prueba> CasosConRabbit()
    {
        yield return new("R01 un modelo.actualizado publicado en RabbitMQ llega al navegador; una reserva no", DesdeRabbit);
    }

    private static async Task DosNavegadores()
    {
        await using FabricaWeb web = new();
        using WebSocket uno = await ConectarAsync(web);
        using WebSocket otro = await ConectarAsync(web);
        await EsperarAsync(() => web.Central.Conectados == 2);

        await web.Central.DifundirAsync(Cambio, CancellationToken.None);

        Exigir(await RecibirAsync(uno) == Cambio && await RecibirAsync(otro) == Cambio, "Los dos reciben el cambio");
    }

    private static async Task NavegadorQueCierra()
    {
        await using FabricaWeb web = new();
        using WebSocket uno = await ConectarAsync(web);
        using WebSocket otro = await ConectarAsync(web);
        await EsperarAsync(() => web.Central.Conectados == 2);

        await uno.CloseAsync(WebSocketCloseStatus.NormalClosure, "Salir", CancellationToken.None);
        await EsperarAsync(() => web.Central.Conectados == 1);
        await web.Central.DifundirAsync(Cambio, CancellationToken.None);
        Exigir(await RecibirAsync(otro) == Cambio, "El que sigue abierto recibe");
    }

    private static async Task EnviosSimultaneos()
    {
        await using FabricaWeb web = new();
        using WebSocket navegador = await ConectarAsync(web);
        await EsperarAsync(() => web.Central.Conectados == 1);

        string[] cambios = Enumerable.Range(1, 200).Select(numero => $"{{\"numero\":{numero}}}").ToArray();
        await Task.WhenAll(cambios.Select(cambio => Task.Run(() => web.Central.DifundirAsync(cambio, CancellationToken.None))));

        HashSet<string> recibidos = new();
        for (int i = 0; i < cambios.Length; i++)
        {
            recibidos.Add(await RecibirAsync(navegador));
        }

        Exigir(recibidos.SetEquals(cambios) && web.Central.Conectados == 1, "Llegan los 200, sin mezclarse y sin cortar la conexión");
    }

    private static async Task SinUpgrade()
    {
        await using FabricaWeb web = new();
        HttpResponseMessage respuesta = await web.CreateClient().GetAsync("/ws/catalogo");
        Exigir(respuesta.StatusCode == HttpStatusCode.BadRequest
            && respuesta.Content.Headers.ContentType?.MediaType == "application/problem+json", "400 como ProblemDetails");
    }

    // El navegador ve el cierre y, como ante cualquier corte, se reconecta y pide la foto completa.
    private static async Task ReconectarATodos()
    {
        await using FabricaWeb web = new();
        using WebSocket uno = await ConectarAsync(web);
        using WebSocket otro = await ConectarAsync(web);
        await EsperarAsync(() => web.Central.Conectados == 2);

        await web.Central.ReconectarATodosAsync();

        Exigir(await RecibeCierreAsync(uno) && await RecibeCierreAsync(otro), "Los dos reciben el cierre");
        await EsperarAsync(() => web.Central.Conectados == 0);
    }

    private static async Task<bool> RecibeCierreAsync(WebSocket socket)
    {
        using CancellationTokenSource limite = new(EsperaMaxima);
        WebSocketReceiveResult recibido = await socket.ReceiveAsync(new byte[256], limite.Token);
        if (recibido.MessageType != WebSocketMessageType.Close)
        {
            return false;
        }

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Recargar", CancellationToken.None);
        return true;
    }

    // Con un RabbitMQ real (el del compose): el consumidor del web declara su cola exclusiva y
    // reenvía lo que llega por modelo.*. Se publica en ronda hasta que el consumidor esté listo.
    private static async Task DesdeRabbit()
    {
        await using FabricaWeb web = new(conRabbit: true);
        using WebSocket navegador = await ConectarAsync(web);
        await using IConnection conexion = await ConexionRabbit.AbrirAsync(OpcionesRabbit.Cargar(), "pruebas-web",
            NullLogger.Instance, CancellationToken.None);
        await using IChannel canal = await conexion.CreateChannelAsync();
        await Topologia.DeclararAsync(canal);

        Task<string> primero = RecibirAsync(navegador, TimeSpan.FromSeconds(30));
        while (!primero.IsCompleted)
        {
            await PublicarAsync(canal, RutasDeEventos.ReservaConfirmada,
                new ReservaConfirmada(Guid.NewGuid(), "juan", "Model Y", 52000, DateTime.UtcNow));
            await PublicarAsync(canal, RutasDeEventos.ModeloActualizado,
                new ModeloActualizado("Model Y", 51000, 5, 2, DateTime.UtcNow));
            await Task.WhenAny(primero, Task.Delay(500));
        }

        JsonElement mensaje = JsonDocument.Parse(await primero).RootElement;
        Exigir(mensaje.GetProperty("tipo").GetString() == "modelo.actualizado"
            && mensaje.GetProperty("modelo").GetProperty("disponibles").GetInt32() == 2,
            "Llega el cambio del catálogo y no la reserva (la cola solo escucha modelo.*)");
    }

    private static async Task PublicarAsync<TEvento>(IChannel canal, string ruta, TEvento evento)
    {
        BasicProperties propiedades = FormatoDeEvento.CrearPropiedades(Guid.NewGuid(), ruta, DateTime.UtcNow);
        await canal.BasicPublishAsync(RutasDeEventos.Exchange, ruta, mandatory: false, propiedades,
            FormatoDeEvento.Serializar(evento));
    }

    private static Task<WebSocket> ConectarAsync(FabricaWeb web)
    {
        Uri direccion = new UriBuilder(web.Server.BaseAddress) { Scheme = "ws", Path = "/ws/catalogo" }.Uri;
        return web.Server.CreateWebSocketClient().ConnectAsync(direccion, CancellationToken.None);
    }

    private static Task<string> RecibirAsync(WebSocket socket)
    {
        return RecibirAsync(socket, EsperaMaxima);
    }

    private static async Task<string> RecibirAsync(WebSocket socket, TimeSpan espera)
    {
        using CancellationTokenSource limite = new(espera);
        byte[] buffer = new byte[4096];
        using MemoryStream mensaje = new();
        WebSocketReceiveResult recibido;
        do
        {
            recibido = await socket.ReceiveAsync(buffer, limite.Token);
            mensaje.Write(buffer, 0, recibido.Count);
        }
        while (!recibido.EndOfMessage);

        return Encoding.UTF8.GetString(mensaje.ToArray());
    }
}
