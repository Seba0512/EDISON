using System.Globalization;
using System.Text;
using Contratos.Eventos;

namespace ServidorDeComprobantes.Dominio;

// Comprobante de una venta acreditada (SC1): vehículo, comprador, importe y fecha. Es distinto del
// comprobante histórico de reserva que genera el servidor principal.
// El nombre del archivo sale solo del id de la venta: es su identidad, así una reentrega (o dos
// instancias con el mismo mensaje) apuntan al mismo archivo y no se generan dos comprobantes.
internal sealed class ComprobanteDeVenta
{
    private const string FormatoDeFecha = "dd-MM-yyyy HH:mm:ss";
    private const string FormatoDeImporte = "0.00";

    private readonly VentaRegistrada _venta;
    private readonly DateTime _fechaUtc;
    private readonly string _generadoPor;

    private ComprobanteDeVenta(VentaRegistrada venta, string generadoPor)
    {
        _venta = venta;
        _fechaUtc = venta.Fecha.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(venta.Fecha, DateTimeKind.Utc)
            : venta.Fecha.ToUniversalTime();
        _generadoPor = generadoPor;
    }

    public Guid IdVenta => _venta.IdVenta;

    // SC3: la URL de webhook que el comprador indicó al pagar, o null si no indicó ninguna.
    public string? UrlWebhook => string.IsNullOrWhiteSpace(_venta.UrlWebhook) ? null : _venta.UrlWebhook.Trim();

    // La fecha del nombre va en UTC para que todas las instancias calculen el mismo nombre,
    // aunque alguna corra con otra zona horaria.
    public string NombreDeArchivo => $"{_fechaUtc:yyyyMMdd}-{_venta.IdVenta:D}.txt";

    public static ComprobanteDeVenta Crear(VentaRegistrada venta, string generadoPor)
    {
        ExigirIdentidad(venta);
        ExigirTexto(venta.Usuario, "el comprador");
        ExigirTexto(venta.Modelo, "el vehículo");
        if (venta.Importe <= 0)
        {
            throw new ComprobanteInvalidoException("El importe de la venta debe ser positivo");
        }

        return new ComprobanteDeVenta(venta, generadoPor);
    }

    public string ArmarTexto()
    {
        StringBuilder texto = new();
        texto.AppendLine("COMPROBANTE DE VENTA");
        texto.AppendLine($"Número de venta: {_venta.IdVenta:D}");
        texto.AppendLine($"Id de la reserva: {_venta.IdReserva:D}");
        texto.AppendLine($"Id del pago: {_venta.IdPago:D}");
        texto.AppendLine($"Vehículo: {Vehiculo()}");
        texto.AppendLine($"Comprador: {_venta.Usuario.Trim()}");
        texto.AppendLine($"Importe: {_venta.Importe.ToString(FormatoDeImporte, CultureInfo.InvariantCulture)}");
        texto.AppendLine($"Fecha: {_fechaUtc.ToLocalTime().ToString(FormatoDeFecha, CultureInfo.InvariantCulture)}");
        texto.AppendLine($"Generado por: {_generadoPor}");
        return texto.ToString();
    }

    // SC3: lo que se envía al webhook. El identificador de la venta permite al receptor reconocer
    // un aviso repetido; el resumen va en "content", el campo que muestran Discord y similares.
    public AvisoDeComprobante ArmarAviso()
    {
        string importe = _venta.Importe.ToString(FormatoDeImporte, CultureInfo.InvariantCulture);
        string fecha = _fechaUtc.ToLocalTime().ToString(FormatoDeFecha, CultureInfo.InvariantCulture);
        return new AvisoDeComprobante(
            $"Comprobante de venta {_venta.IdVenta:D} — {Vehiculo()} — {_venta.Usuario.Trim()} — " +
            $"${importe} — {fecha}",
            _venta.IdVenta, _venta.IdReserva, _venta.Modelo.Trim(), _venta.Usuario.Trim(),
            _venta.Importe, _fechaUtc, NombreDeArchivo, _generadoPor);
    }

    private string Vehiculo()
    {
        string modelo = _venta.Modelo.Trim();
        string descripcion = _venta.DescripcionModelo?.Trim() ?? string.Empty;
        return descripcion.Length == 0 ? modelo : $"{modelo} — {descripcion}";
    }

    private static void ExigirIdentidad(VentaRegistrada venta)
    {
        if (venta.IdVenta == Guid.Empty || venta.IdReserva == Guid.Empty || venta.IdPago == Guid.Empty)
        {
            throw new ComprobanteInvalidoException("La venta debe traer los ids de venta, reserva y pago");
        }
    }

    private static void ExigirTexto(string? valor, string campo)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            throw new ComprobanteInvalidoException($"La venta no trae {campo}");
        }
    }
}

// Cuerpo JSON del webhook de SC3 (§8.4). Es una estructura de datos: se serializa en camelCase.
internal sealed record AvisoDeComprobante(string Content, Guid IdVenta, Guid IdReserva, string Modelo,
    string Comprador, decimal Importe, DateTime Fecha, string Archivo, string GeneradoPor);

// Una venta que no respeta el contrato: reintentarla no la arregla, va a la cola de muertos.
internal sealed class ComprobanteInvalidoException : Exception
{
    public ComprobanteInvalidoException(string mensaje) : base(mensaje)
    {
    }
}
