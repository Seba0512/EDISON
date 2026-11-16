using System.Text;
using Common;
using ServidorDeComprobantes;
using ServidorDeComprobantes.Aplicacion;
using ServidorDeComprobantes.Entrada;
using ServidorDeComprobantes.Infraestructura;

// Servidor de comprobantes (SC): consume venta.registrada de la work queue comprobantes.ventas y
// genera un comprobante por venta (SC1). Se escala con docker compose --scale (SC2). Opcionalmente
// avisa a un webhook externo (SC3). Este archivo solo arma las piezas (wiring).
Console.OutputEncoding = Encoding.UTF8;
try
{
    ConfiguracionServidorDeComprobantes configuracion = ConfiguracionServidorDeComprobantes.Cargar();
    await Construir(args, configuracion).RunAsync();
    return 0;
}
catch (ConfiguracionInvalidaException excepcion)
{
    Console.Error.WriteLine($"Configuración inválida: {excepcion.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Servidor de comprobantes detenido antes de terminar de arrancar.");
    return 0;
}

static IHost Construir(string[] args, ConfiguracionServidorDeComprobantes configuracion)
{
    HostApplicationBuilder constructor = Host.CreateApplicationBuilder(args);
    constructor.Services.AddSingleton(configuracion.Rabbit);
    constructor.Services.AddSingleton<IComprobantesDeVenta>(
        new ComprobantesDeVentaEnDisco(configuracion.Directorio));
    constructor.Services.AddSingleton(
        new OpcionesDeGeneracion(configuracion.Demora, Environment.MachineName));
    constructor.Services.AddSingleton(servicios => CrearNotificador(configuracion.Webhook, servicios));
    constructor.Services.AddSingleton<GeneracionDeComprobantes>();
    constructor.Services.AddHostedService<ConsumidorDeVentas>();
    return constructor.Build();
}

// Sin SC3 se usa un notificador que no hace nada: la generación no pregunta si está habilitado.
static INotificadorDeComprobantes CrearNotificador(OpcionesDeWebhook? webhook, IServiceProvider servicios)
{
    ILogger<NotificadorWebhook> log = servicios.GetRequiredService<ILogger<NotificadorWebhook>>();
    if (webhook is null)
    {
        log.LogInformation("Webhook de comprobantes (SC3) deshabilitado");
        return new SinNotificacion();
    }

    if (!webhook.Destino.TieneListaBlanca)
    {
        log.LogWarning("SC3 habilitado sin lista blanca de hosts: se acepta cualquier destino http/https");
    }

    log.LogInformation("Webhook de comprobantes (SC3) habilitado{Global}",
        webhook.UrlGlobal is null ? string.Empty : $"; destino global {webhook.UrlGlobal.Host}");
    return new NotificadorWebhook(
        NotificadorWebhook.CrearClienteHttp(NotificadorWebhook.TiempoMaximoPorIntento), webhook, log);
}
