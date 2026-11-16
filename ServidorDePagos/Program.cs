using Common;
using MySqlConnector;
using ServidorDePagos;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Dominio.Repositorios;
using ServidorDePagos.Infraestructura;

// Esqueleto del servidor de gestión de pagos: arma las dependencias y espera a la base. La API
// REST, el procesamiento en segundo plano y la notificación al servidor principal se suman encima.
const int IntentosDeConexionConLaBase = 15;
TimeSpan demoraEntreIntentos = TimeSpan.FromSeconds(2);

Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    ConfiguracionServidorDePagos configuracion = ConfiguracionServidorDePagos.Cargar();
    WebApplication aplicacion = ConstruirAplicacion(args, configuracion);
    CancellationToken cierre = aplicacion.Lifetime.ApplicationStopping;
    await aplicacion.Services.GetRequiredService<FabricaDeConexionesMysql>()
        .EsperarDisponibilidadAsync(IntentosDeConexionConLaBase, demoraEntreIntentos, cierre);
    await aplicacion.RunAsync();
    return 0;
}
catch (ConfiguracionInvalidaException excepcion)
{
    Console.Error.WriteLine($"Configuración inválida: {excepcion.Message}");
    return 1;
}
catch (MySqlException excepcion)
{
    Console.Error.WriteLine($"Error de MySQL en el servidor de pagos: {excepcion.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Servidor de pagos detenido antes de terminar de arrancar.");
    return 0;
}

static WebApplication ConstruirAplicacion(string[] args, ConfiguracionServidorDePagos configuracion)
{
    WebApplicationBuilder constructor = WebApplication.CreateBuilder(args);
    constructor.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(configuracion.Puerto));
    constructor.Services.AddSingleton(new FabricaDeConexionesMysql(configuracion.CadenaDeConexion));
    constructor.Services.AddSingleton<IRepositorioDePagos, MysqlRepositorioDePagos>();
    constructor.Services.AddSingleton<IReglaDeAprobacion, AprobacionPorTarjeta>();
    return constructor.Build();
}
