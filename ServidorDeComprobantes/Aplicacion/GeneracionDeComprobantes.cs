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

// Demora simulada (para ver el reparto entre instancias) e identificación de quién lo genera.
internal sealed record OpcionesDeGeneracion(TimeSpan Demora, string GeneradoPor);

internal sealed record ResultadoDeGeneracion(string Archivo, bool Nuevo);

// Caso de uso de SC1: una venta registrada produce un único comprobante. Idempotente: si el
// comprobante ya existe (una instancia murió después de escribirlo y antes del ack), no se
// regenera y el mensaje se confirma igual.
internal sealed class GeneracionDeComprobantes
{
    private readonly IComprobantesDeVenta _comprobantes;
    private readonly OpcionesDeGeneracion _opciones;

    public GeneracionDeComprobantes(IComprobantesDeVenta comprobantes, OpcionesDeGeneracion opciones)
    {
        _comprobantes = comprobantes;
        _opciones = opciones;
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
        return new ResultadoDeGeneracion(archivo, nuevo);
    }
}
