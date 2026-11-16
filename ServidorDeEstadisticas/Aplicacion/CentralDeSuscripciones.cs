using System.Collections.Concurrent;
using System.Threading.Channels;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Aplicacion;

// Reparte los cambios de cifras a quienes siguen un modelo en vivo (CA1). Cada suscriptor tiene su
// propio Channel: el consumidor de eventos publica sin esperar a nadie y cada stream gRPC lee a su
// ritmo. Un cliente lento no frena la proyección ni a los demás suscriptores.
internal sealed class CentralDeSuscripciones
{
    // Cada aviso es la foto completa de las cifras, así que si un cliente se atrasa alcanza con
    // conservar las últimas: se descartan las más viejas.
    private const int AvisosPendientesPorSuscriptor = 10;

    private readonly ConcurrentDictionary<Guid, Suscripcion> _suscripciones = new();
    private volatile bool _cerrada;

    public int Cantidad => _suscripciones.Count;

    public Suscripcion Suscribir(string modelo)
    {
        Suscripcion suscripcion = new(modelo, Crear(), this);
        _suscripciones[suscripcion.Id] = suscripcion;
        if (_cerrada)
        {
            suscripcion.Completar();
        }

        return suscripcion;
    }

    // Se llama después del commit: nadie ve una cifra que la base todavía podría deshacer.
    public void Publicar(DatosDeEstadistica cifras)
    {
        foreach (Suscripcion suscripcion in _suscripciones.Values)
        {
            suscripcion.Avisar(cifras);
        }
    }

    // Al apagar el servidor: los streams terminan normalmente en lugar de quedar abiertos y
    // demorar el cierre del host.
    public void CerrarTodas()
    {
        _cerrada = true;
        foreach (Suscripcion suscripcion in _suscripciones.Values)
        {
            suscripcion.Completar();
        }
    }

    private void Quitar(Suscripcion suscripcion) => _suscripciones.TryRemove(suscripcion.Id, out _);

    private static Channel<DatosDeEstadistica> Crear()
    {
        return Channel.CreateBounded<DatosDeEstadistica>(
            new BoundedChannelOptions(AvisosPendientesPorSuscriptor)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
    }

    // Un suscriptor activo. Dispose lo da de baja; el stream gRPC lo usa con using, así la baja
    // ocurre aunque el cliente corte o la escritura falle.
    internal sealed class Suscripcion : IDisposable
    {
        private readonly Channel<DatosDeEstadistica> _canal;
        private readonly CentralDeSuscripciones _central;

        public Suscripcion(string modelo, Channel<DatosDeEstadistica> canal, CentralDeSuscripciones central)
        {
            Modelo = modelo;
            _canal = canal;
            _central = central;
        }

        public Guid Id { get; } = Guid.NewGuid();
        public string Modelo { get; }
        public ChannelReader<DatosDeEstadistica> Cambios => _canal.Reader;

        // Mismo criterio que la base: el nombre del modelo no distingue mayúsculas.
        public void Avisar(DatosDeEstadistica cifras)
        {
            if (string.Equals(cifras.Modelo, Modelo, StringComparison.OrdinalIgnoreCase))
            {
                _canal.Writer.TryWrite(cifras);
            }
        }

        public void Completar() => _canal.Writer.TryComplete();

        public void Dispose()
        {
            _central.Quitar(this);
            Completar();
        }
    }
}
