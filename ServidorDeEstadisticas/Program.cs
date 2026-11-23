using System.Text;
using Common;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using ServidorDeEstadisticas;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using ServidorDeEstadisticas.Grpc;
using ServidorDeEstadisticas.Infraestructura;

// Servidor de estadísticas (SEC): proyecta los eventos de RabbitMQ en cifras comerciales (SEC1,
// SEC2) y las expone por gRPC (§10.3), incluido el seguimiento en vivo de un modelo con server
// streaming (CA1). Este archivo solo arma las piezas (wiring).
Console.OutputEncoding = Encoding.UTF8;
try
{
    ConfiguracionServidorDeEstadisticas configuracion = ConfiguracionServidorDeEstadisticas.Cargar();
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
    Console.WriteLine("Servidor de estadísticas detenido antes de terminar de arrancar.");
    return 0;
}

static WebApplication Construir(string[] args, ConfiguracionServidorDeEstadisticas configuracion)
{
    WebApplicationBuilder constructor = WebApplication.CreateBuilder(args);
    ConfigurarKestrel(constructor.WebHost);
    RegistrarAplicacion(constructor.Services, configuracion);
    WebApplication aplicacion = constructor.Build();
    aplicacion.MapGrpcService<EstadisticasGrpc>();
    CerrarSuscripcionesAlDetener(aplicacion);
    return aplicacion;
}

// Un stream de seguimiento no termina solo: al apagar, se completan todas las suscripciones para
// que los streams cierren en orden y el host no espere hasta agotar su plazo de cierre.
static void CerrarSuscripcionesAlDetener(WebApplication aplicacion)
{
    CentralDeSuscripciones suscripciones = aplicacion.Services.GetRequiredService<CentralDeSuscripciones>();
    aplicacion.Lifetime.ApplicationStopping.Register(suscripciones.CerrarTodas);
}

// gRPC sin TLS (h2c): el endpoint acepta solo HTTP/2, si no el cliente falla (trampa 15). En Docker
// el puerto lo fija ASPNETCORE_HTTP_PORTS; fuera de Docker se usa el 5003 que publica el compose.
static void ConfigurarKestrel(ConfigureWebHostBuilder servidorWeb)
{
    const int PuertoGrpcPorDefecto = 5003;
    servidorWeb.ConfigureKestrel(kestrel =>
    {
        kestrel.AddServerHeader = false;
        kestrel.ConfigureEndpointDefaults(endpoint => endpoint.Protocols = HttpProtocols.Http2);
    });
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"))
        && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
    {
        servidorWeb.UseUrls($"http://localhost:{PuertoGrpcPorDefecto}");
    }
}

// Todo singleton: no hay estado por pedido. La espera de la base se registra antes que el
// consumidor, así no se toma ningún evento sin una base donde proyectarlo.
static void RegistrarAplicacion(IServiceCollection servicios, ConfiguracionServidorDeEstadisticas configuracion)
{
    servicios.AddSingleton(configuracion.Rabbit);
    servicios.AddSingleton(new FabricaDeConexionesMysql(configuracion.CadenaDeConexion));
    servicios.AddSingleton<IAlmacenDeEstadisticas, MysqlAlmacenDeEstadisticas>();
    servicios.AddSingleton<IConsultasDeEstadisticas, MysqlConsultasDeEstadisticas>();
    servicios.AddSingleton<ProyeccionDeEventos>();
    servicios.AddSingleton<CentralDeSuscripciones>();
    servicios.AddHostedService<EsperaDeLaBaseDeDatos>();
    servicios.AddHostedService<ConsumidorDeEventos>();
    servicios.AddGrpc(opciones => opciones.Interceptors.Add<InterceptorDeErrores>());
}
