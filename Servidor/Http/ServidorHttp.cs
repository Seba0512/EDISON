using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Servidor.Grpc;

namespace Servidor.Http;

// Kestrel embebido en el servidor principal (§9.4), al lado del servidor TCP propio y no en su
// lugar: el cliente de consola del OB1/OB2 sigue hablando el mismo protocolo. Escucha en dos
// puertos: gRPC solo HTTP/2 sin TLS (trampa 15) y el webhook de pagos en HTTP/1.1.
// No arma los servicios de dominio: Program los registra como singleton, así gRPC, el webhook y el
// protocolo TCP comparten las mismas instancias y el mismo candado global (trampa 10).
internal sealed class ServidorHttp : IAsyncDisposable
{
    // Parte del cierre ordenado: tiene que entrar en los 20 s de gracia de Compose.
    private static readonly TimeSpan PlazoDeCierre = TimeSpan.FromSeconds(5);

    private readonly WebApplication _aplicacion;
    private readonly ConfiguracionServidor _configuracion;
    private bool _iniciado;

    public ServidorHttp(ConfiguracionServidor configuracion, Action<IServiceCollection> registrarServicios)
    {
        _configuracion = configuracion;
        WebApplicationBuilder constructor = WebApplication.CreateBuilder();
        ConfigurarKestrel(constructor.WebHost, configuracion);
        ConfigurarRegistro(constructor.Logging);
        // Las señales SIGTERM/SIGINT ya las atiende Program: el host no registra las suyas.
        constructor.Services.AddSingleton<IHostLifetime, SinCicloDeVidaPropio>();
        constructor.Services.Configure<HostOptions>(opciones => opciones.ShutdownTimeout = PlazoDeCierre);
        // El de errores rodea a todos; el de administración solo al servicio que cambia precios.
        constructor.Services.AddGrpc(opciones => opciones.Interceptors.Add<InterceptorDeErrores>())
            .AddServiceOptions<AdministracionGrpc>(opciones => opciones.Interceptors.Add<InterceptorDeAdministracion>());
        registrarServicios(constructor.Services);
        _aplicacion = constructor.Build();
        _aplicacion.Use(SoloEnSuPuerto);
        _aplicacion.MapGrpcService<AutenticacionGrpc>();
        _aplicacion.MapGrpcService<CatalogoGrpc>();
        _aplicacion.MapGrpcService<ReservasGrpc>();
        _aplicacion.MapGrpcService<AdministracionGrpc>();
        WebhookDePagos.Mapear(_aplicacion);
    }

    public async Task IniciarAsync(CancellationToken token)
    {
        _iniciado = true;
        await _aplicacion.StartAsync(token);
        Console.WriteLine(
            $"gRPC escuchando en el puerto {_configuracion.PuertoGrpc}; " +
            $"webhook de pagos en el puerto {_configuracion.PuertoWebhook}.");
    }

    // Deja de aceptar pedidos y espera, con tope, a los que están en curso. Si nunca arrancó (falló
    // la inicialización antes) no hay nada que detener.
    public async Task<bool> DetenerAsync()
    {
        if (!_iniciado)
        {
            return true;
        }

        using CancellationTokenSource plazo = new(PlazoDeCierre);
        try
        {
            await _aplicacion.StopAsync(plazo.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Hay pedidos gRPC o del webhook que no terminaron antes del cierre.");
            return false;
        }
    }

    public ValueTask DisposeAsync() => _aplicacion.DisposeAsync();

    private static void ConfigurarKestrel(ConfigureWebHostBuilder servidorWeb, ConfiguracionServidor configuracion)
    {
        servidorWeb.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Listen(configuracion.ListenIp, configuracion.PuertoGrpc,
                endpoint => endpoint.Protocols = HttpProtocols.Http2);
            kestrel.Listen(configuracion.ListenIp, configuracion.PuertoWebhook,
                endpoint => endpoint.Protocols = HttpProtocols.Http1);
        });
    }

    // La consola del servidor también recibe la orden "salir": solo se registran avisos y errores
    // de ASP.NET, y los mensajes propios en una línea.
    private static void ConfigurarRegistro(ILoggingBuilder registro)
    {
        registro.ClearProviders();
        registro.AddSimpleConsole(opciones =>
        {
            opciones.SingleLine = true;
            opciones.TimestampFormat = "HH:mm:ss ";
        });
        registro.AddFilter("Microsoft", LogLevel.Warning);
        registro.AddFilter("Grpc", LogLevel.Warning);
    }

    // Cada puerto atiende solo lo suyo: el webhook no expone gRPC y el puerto gRPC no expone el webhook.
    // Se mira el puerto local de la conexión y no el Host del pedido, que cambia con el mapeo de Docker.
    private Task SoloEnSuPuerto(HttpContext contexto, Func<Task> siguiente)
    {
        bool esWebhook = contexto.Request.Path.StartsWithSegments(RutasHttp.Webhooks);
        int puertoEsperado = esWebhook ? _configuracion.PuertoWebhook : _configuracion.PuertoGrpc;
        if (contexto.Connection.LocalPort == puertoEsperado)
        {
            return siguiente();
        }

        contexto.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private sealed class SinCicloDeVidaPropio : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken token) => Task.CompletedTask;

        public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    }
}

internal static class RutasHttp
{
    public const string Webhooks = "/webhooks";
    public const string WebhookDePagos = "/webhooks/pagos";
}
