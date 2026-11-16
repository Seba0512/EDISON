using Contratos.Mensajeria;
using MySqlConnector;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Infraestructura;

// Consume estadisticas.eventos, proyecta cada evento y, ya confirmado en la base, avisa a quienes
// siguen ese modelo en vivo. Una sola instancia de SEC: los mensajes se procesan de a uno.
internal sealed class ConsumidorDeEventos : ConsumidorDeCola
{
    private const ushort Prefetch = 10;

    private readonly ProyeccionDeEventos _proyeccion;
    private readonly CentralDeSuscripciones _suscripciones;

    public ConsumidorDeEventos(OpcionesRabbit opciones, ProyeccionDeEventos proyeccion,
        CentralDeSuscripciones suscripciones, ILogger<ConsumidorDeEventos> log) : base(opciones, log)
    {
        _proyeccion = proyeccion;
        _suscripciones = suscripciones;
    }

    protected override string Cola => Topologia.ColaEstadisticas;
    protected override string NombreDelCliente => "edison-estadisticas";
    protected override ushort MensajesSinConfirmar => Prefetch;

    protected override async Task ProcesarAsync(EventoRecibido evento, CancellationToken token)
    {
        if (!_proyeccion.Reconoce(evento.Ruta))
        {
            Log.LogWarning("Se ignora {Ruta} {Id}: las estadísticas no lo usan", evento.Ruta, evento.Id);
            return;
        }

        IReadOnlyList<DatosDeEstadistica> cambios = await _proyeccion.ProyectarAsync(evento, token);
        if (cambios.Count == 0)
        {
            Log.LogInformation("Evento repetido {Ruta} {Id}: ya estaba proyectado", evento.Ruta, evento.Id);
        }

        foreach (DatosDeEstadistica cifras in cambios)
        {
            Log.LogInformation(
                "{Ruta} {Id} → {Modelo}: confirmadas {Confirmadas}, canceladas {Canceladas}, " +
                "ventas {Ventas}, facturado {Facturado}", evento.Ruta, evento.Id, cifras.Modelo,
                cifras.ReservasConfirmadas, cifras.ReservasCanceladas, cifras.Ventas, cifras.Facturado);
            _suscripciones.Publicar(cifras);
        }
    }

    // Una base sin esquema se arregla aplicando el script: mientras tanto el evento vuelve a la
    // cola en lugar de terminar en la de muertos.
    protected override bool EsTransitorio(Exception error)
        => base.EsTransitorio(error)
           || error is MySqlException sinEsquema && FabricaDeConexionesMysql.EsFaltaDeEsquema(sinEsquema);
}
