using Contratos.Eventos;
using ServidorDeComprobantes.Dominio;

namespace ServidorDeComprobantes.Aplicacion;

// Dónde se guardan los comprobantes (Variaciones Protegidas: hoy un volumen compartido en disco).
internal interface IComprobantesDeVenta
{
    bool Existe(string nombreDeArchivo);

    // Publica el comprobante sin pisar uno existente. false si otra instancia lo publicó primero.
    Task<bool> GuardarAsync(string nombreDeArchivo, string texto, CancellationToken token);
}

// SC3 opcional: avisar a un webhook externo que el comprobante quedó generado. Nunca lanza por un
// fallo del destino: el comprobante ya está en disco y el aviso es solo una notificación.
internal interface INotificadorDeComprobantes
{
    Task NotificarAsync(ComprobanteDeVenta comprobante, CancellationToken token);
}

// Null Object para cuando SC3 está apagado (el valor por defecto): no hace ninguna llamada de red.
internal sealed class SinNotificacion : INotificadorDeComprobantes
{
    public Task NotificarAsync(ComprobanteDeVenta comprobante, CancellationToken token) => Task.CompletedTask;
}

// Demora simulada (para ver el reparto entre instancias) e identificación de quién lo genera.
internal sealed record OpcionesDeGeneracion(TimeSpan Demora, string GeneradoPor);

internal sealed record ResultadoDeGeneracion(string Archivo, bool Nuevo);

// Caso de uso de SC1: una venta registrada produce un único comprobante. Idempotente: si el
// comprobante ya existe (una instancia murió después de escribirlo y antes del ack), no se
// regenera y el mensaje se confirma igual.
// SC3: avisa solo la instancia que publicó el comprobante. Así una reentrega o dos instancias con
// la misma venta no mandan dos avisos; el costo es que, si la instancia muere entre escribir y
// avisar, ese aviso se pierde (es una notificación opcional y el comprobante sí quedó).
internal sealed class GeneracionDeComprobantes
{
    private readonly IComprobantesDeVenta _comprobantes;
    private readonly OpcionesDeGeneracion _opciones;
    private readonly INotificadorDeComprobantes _notificador;

    public GeneracionDeComprobantes(IComprobantesDeVenta comprobantes, OpcionesDeGeneracion opciones,
        INotificadorDeComprobantes notificador)
    {
        _comprobantes = comprobantes;
        _opciones = opciones;
        _notificador = notificador;
    }

    public async Task<ResultadoDeGeneracion> GenerarAsync(VentaRegistrada venta, CancellationToken token)
    {
        ComprobanteDeVenta comprobante = ComprobanteDeVenta.Crear(venta, _opciones.GeneradoPor);
        string archivo = comprobante.NombreDeArchivo;
        if (_comprobantes.Existe(archivo))
        {
            return new ResultadoDeGeneracion(archivo, Nuevo: false);
        }

        await Task.Delay(_opciones.Demora, token);
        bool nuevo = await _comprobantes.GuardarAsync(archivo, comprobante.ArmarTexto(), token);
        if (nuevo)
        {
            await _notificador.NotificarAsync(comprobante, token);
        }

        return new ResultadoDeGeneracion(archivo, nuevo);
    }
}
