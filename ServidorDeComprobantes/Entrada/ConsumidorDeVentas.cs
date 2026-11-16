using Contratos.Eventos;
using Contratos.Mensajeria;
using ServidorDeComprobantes.Aplicacion;

namespace ServidorDeComprobantes.Entrada;

// Competing consumer de comprobantes.ventas (SC2): todas las instancias leen la misma cola y cada
// venta la procesa una sola. Con prefetch 1 (el valor por defecto de ConsumidorDeCola) una
// instancia ocupada no acapara ventas y el reparto sigue a la que está libre.
internal sealed class ConsumidorDeVentas : ConsumidorDeCola
{
    private readonly GeneracionDeComprobantes _generacion;

    public ConsumidorDeVentas(OpcionesRabbit opciones, GeneracionDeComprobantes generacion,
        ILogger<ConsumidorDeVentas> log) : base(opciones, log)
    {
        _generacion = generacion;
    }

    protected override string Cola => Topologia.ColaComprobantes;

    // Cada contenedor tiene su hostname: en el panel se ve una conexión por instancia.
    protected override string NombreDelCliente => $"edison-comprobantes-{Environment.MachineName}";

    protected override async Task ProcesarAsync(EventoRecibido evento, CancellationToken token)
    {
        if (evento.Ruta != RutasDeEventos.VentaRegistrada)
        {
            Log.LogWarning("Se ignora {Ruta} {Id}: los comprobantes solo usan ventas", evento.Ruta, evento.Id);
            return;
        }

        ResultadoDeGeneracion resultado =
            await _generacion.GenerarAsync(evento.Leer<VentaRegistrada>(), token);
        Log.LogInformation(resultado.Nuevo
                ? "Comprobante {Archivo} generado por {Instancia}"
                : "Comprobante {Archivo} ya existía; {Instancia} no lo regenera",
            resultado.Archivo, Environment.MachineName);
    }

    // Un problema del volumen (lleno, sin permisos) se arregla afuera: la venta vuelve a la cola
    // en lugar de perder su comprobante en la de muertos.
    protected override bool EsTransitorio(Exception error)
        => base.EsTransitorio(error) || error is IOException or UnauthorizedAccessException;
}
