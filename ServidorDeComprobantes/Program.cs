using System.Text;
using Common;
using ServidorDeComprobantes;
using ServidorDeComprobantes.Aplicacion;
using ServidorDeComprobantes.Entrada;
using ServidorDeComprobantes.Infraestructura;

// Servidor de comprobantes (SC): consume venta.registrada de la work queue comprobantes.ventas y
// genera un comprobante por venta (SC1). Se escala con docker compose --scale (SC2). Este archivo
// solo arma las piezas (wiring). El webhook opcional (SC3) se suma en el día 4 del plan.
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
    constructor.Services.AddSingleton<GeneracionDeComprobantes>();
    constructor.Services.AddHostedService<ConsumidorDeVentas>();
    return constructor.Build();
}
