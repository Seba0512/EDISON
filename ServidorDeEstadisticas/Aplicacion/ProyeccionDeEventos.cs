using Contratos.Eventos;
using Contratos.Mensajeria;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Aplicacion;

// Traduce cada evento de integración en cambios sobre las cifras de un modelo (SEC1, SEC2).
// El comportamiento varía según la routing key: en lugar de un switch hay un diccionario
// ruta → manejador (polimorfismo), así sumar un evento nuevo es agregar una entrada (OCP).
// Idempotente: el id del evento se registra en la misma unidad de trabajo que sus cifras, así una
// reentrega no cuenta dos veces.
internal sealed class ProyeccionDeEventos
{
    private delegate Task<EstadisticaDeModelo> ManejadorDeEvento(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token);

    private readonly IAlmacenDeEstadisticas _almacen;
    private readonly IReadOnlyDictionary<string, ManejadorDeEvento> _manejadores;

    public ProyeccionDeEventos(IAlmacenDeEstadisticas almacen)
    {
        _almacen = almacen;
        _manejadores = new Dictionary<string, ManejadorDeEvento>
        {
            [RutasDeEventos.ReservaConfirmada] = ProyectarConfirmacionAsync,
            [RutasDeEventos.ReservaCancelada] = ProyectarCancelacionAsync,
            [RutasDeEventos.VentaRegistrada] = ProyectarVentaAsync,
            [RutasDeEventos.ModeloActualizado] = ProyectarActualizacionAsync,
            [RutasDeEventos.ModeloEliminado] = ProyectarBajaAsync
        };
    }

    // La cola recibe modelo.*: un evento de modelo que todavía no existe en el contrato no es un
    // error, simplemente no le interesa a las estadísticas.
    public bool Reconoce(string ruta) => _manejadores.ContainsKey(ruta);

    // Devuelve las cifras que cambiaron; vacío si el evento ya se había proyectado.
    public async Task<IReadOnlyList<DatosDeEstadistica>> ProyectarAsync(EventoRecibido evento,
        CancellationToken token)
    {
        ManejadorDeEvento manejador = ManejadorDe(evento.Ruta);
        await using IProyeccionEnCurso proyeccion = await _almacen.IniciarAsync(token);
        if (!await proyeccion.RegistrarEventoAsync(evento.Id, token))
        {
            return Array.Empty<DatosDeEstadistica>();
        }

        EstadisticaDeModelo estadistica = await manejador(evento, proyeccion, token);
        await proyeccion.GuardarAsync(estadistica, token);
        await proyeccion.ConfirmarAsync(token);
        return new[] { estadistica.TomarDatos() };
    }

    private ManejadorDeEvento ManejadorDe(string ruta)
    {
        return _manejadores.TryGetValue(ruta, out ManejadorDeEvento? manejador)
            ? manejador
            : throw new EventoInvalidoException($"Las estadísticas no proyectan '{ruta}'");
    }

    private static async Task<EstadisticaDeModelo> ProyectarConfirmacionAsync(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token)
    {
        ReservaConfirmada confirmada = evento.Leer<ReservaConfirmada>();
        EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(
            EstadisticaDeModelo.NombreValidado(confirmada.Modelo), token);
        estadistica.AplicarConfirmacion(confirmada.Fecha);
        return estadistica;
    }

    private static async Task<EstadisticaDeModelo> ProyectarCancelacionAsync(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token)
    {
        ReservaCancelada cancelada = evento.Leer<ReservaCancelada>();
        EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(
            EstadisticaDeModelo.NombreValidado(cancelada.Modelo), token);
        estadistica.AplicarCancelacion(cancelada.Fecha);
        return estadistica;
    }

    // La venta se valida antes de tocar la base; si ya estaba registrada no vuelve a facturar.
    private static async Task<EstadisticaDeModelo> ProyectarVentaAsync(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token)
    {
        VentaRegistrada registrada = evento.Leer<VentaRegistrada>();
        VentaProyectada venta = VentaProyectada.Crear(registrada.IdVenta, registrada.Modelo,
            registrada.Importe, registrada.Fecha);
        EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(venta.Modelo, token);
        if (await proyeccion.AgregarVentaAsync(venta, token))
        {
            estadistica.AplicarVenta(venta);
        }

        return estadistica;
    }

    private static async Task<EstadisticaDeModelo> ProyectarActualizacionAsync(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token)
    {
        ModeloActualizado actualizado = evento.Leer<ModeloActualizado>();
        EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(
            EstadisticaDeModelo.NombreValidado(actualizado.Modelo), token);
        estadistica.RegistrarActualizacion(actualizado.Fecha);
        return estadistica;
    }

    private static async Task<EstadisticaDeModelo> ProyectarBajaAsync(EventoRecibido evento,
        IProyeccionEnCurso proyeccion, CancellationToken token)
    {
        ModeloEliminado eliminado = evento.Leer<ModeloEliminado>();
        EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(
            EstadisticaDeModelo.NombreValidado(eliminado.Modelo), token);
        estadistica.RegistrarBaja(eliminado.Fecha);
        return estadistica;
    }
}
