using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Tests;

// Doble del almacén con la misma semántica transaccional: lo hecho en una proyección solo queda
// guardado si se confirma.
internal sealed class AlmacenEnMemoria : IAlmacenDeEstadisticas
{
    public HashSet<Guid> Eventos { get; } = new();
    public Dictionary<Guid, VentaProyectada> Ventas { get; } = new();
    public Dictionary<string, DatosDeEstadistica> Modelos { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Confirmaciones { get; private set; }

    public Task<IProyeccionEnCurso> IniciarAsync(CancellationToken token)
        => Task.FromResult<IProyeccionEnCurso>(new Proyeccion(this));

    private sealed class Proyeccion : IProyeccionEnCurso
    {
        private readonly AlmacenEnMemoria _almacen;
        private readonly List<Guid> _eventos = new();
        private readonly List<VentaProyectada> _ventas = new();
        private readonly List<DatosDeEstadistica> _modelos = new();

        public Proyeccion(AlmacenEnMemoria almacen)
        {
            _almacen = almacen;
        }

        public Task<bool> RegistrarEventoAsync(Guid idEvento, CancellationToken token)
        {
            bool nuevo = !_almacen.Eventos.Contains(idEvento) && !_eventos.Contains(idEvento);
            if (nuevo) _eventos.Add(idEvento);
            return Task.FromResult(nuevo);
        }

        public Task<EstadisticaDeModelo> ObtenerParaActualizarAsync(string modelo, CancellationToken token)
        {
            return Task.FromResult(_almacen.Modelos.TryGetValue(modelo, out DatosDeEstadistica? datos)
                ? EstadisticaDeModelo.Restaurar(datos)
                : EstadisticaDeModelo.Nueva(modelo));
        }

        public Task GuardarAsync(EstadisticaDeModelo estadistica, CancellationToken token)
        {
            _modelos.Add(estadistica.TomarDatos());
            return Task.CompletedTask;
        }

        public Task<bool> AgregarVentaAsync(VentaProyectada venta, CancellationToken token)
        {
            bool nueva = !_almacen.Ventas.ContainsKey(venta.IdVenta);
            if (nueva) _ventas.Add(venta);
            return Task.FromResult(nueva);
        }

        public Task ConfirmarAsync(CancellationToken token)
        {
            _eventos.ForEach(id => _almacen.Eventos.Add(id));
            _ventas.ForEach(venta => _almacen.Ventas[venta.IdVenta] = venta);
            _modelos.ForEach(datos => _almacen.Modelos[datos.Modelo] = datos);
            _almacen.Confirmaciones++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
