using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;

namespace Servidor.Dominio.Servicios;

// Lo que avisa el servidor de pagos cuando acredita un pago (§8.3), ya con la firma verificada.
public sealed record PagoAcreditado(
    Guid IdPago,
    Guid IdReserva,
    string Usuario,
    decimal Importe,
    DateTime AcreditadoEn,
    string? UrlWebhookComprobante);

// Nueva en false: el pago ya había generado esta venta y el aviso era una repetición.
public sealed record ResultadoDeVenta(Guid IdVenta, bool Nueva);

// SP1 y SP3: un pago acreditado convierte la reserva confirmada en venta, una sola vez. El aviso
// llega at-least-once (reintentos, reenvío manual), así que un pago repetido devuelve la venta que
// ya generó. Corre bajo el candado global, igual que las operaciones del protocolo TCP: mientras se
// vende nadie puede cancelar la reserva ni cambiarle el pago.
public sealed class ServicioDeVentas
{
    private readonly IRepositorioDeVentas _ventas;
    private readonly IRepositorioDeReservas _reservas;
    private readonly IRepositorioDeModelos _modelos;
    private readonly CandadoGlobal _candado;

    public ServicioDeVentas(
        IRepositorioDeVentas ventas,
        IRepositorioDeReservas reservas,
        IRepositorioDeModelos modelos,
        CandadoGlobal candado)
    {
        _ventas = ventas;
        _reservas = reservas;
        _modelos = modelos;
        _candado = candado;
    }

    public async Task<ResultadoDeVenta> RegistrarVentaAsync(PagoAcreditado pago)
    {
        await _candado.TomarAsync();
        try
        {
            // Primera barrera: el código. La segunda son las UNIQUE de la tabla ventas.
            if (await _ventas.BuscarPorPagoAsync(pago.IdPago) is Venta existente)
            {
                return Repetida(existente, pago);
            }

            Reserva reserva = await _reservas.BuscarAsync(pago.IdReserva)
                ?? throw new RecursoInexistenteException($"No existe la reserva {pago.IdReserva}");
            if (!reserva.FueHechaPor(pago.Usuario))
            {
                throw new AccesoDenegadoException("El pago no es del usuario que hizo la reserva");
            }

            // La venta valida el importe contra el precio reservado antes de tocar la reserva.
            Venta venta = new(reserva, pago.IdPago, pago.Importe, FechaDeVenta(pago.AcreditadoEn));
            reserva.RegistrarVenta(pago.IdPago);
            EventoDeIntegracion evento = FabricaDeEventos.VentaRegistrada(
                venta, await DescripcionDelModeloAsync(reserva), pago.UrlWebhookComprobante);
            if (await _ventas.RegistrarAsync(venta, reserva, Actividad.VentaPagada(reserva.NombreModelo), new[] { evento }))
            {
                return new ResultadoDeVenta(venta.Id, Nueva: true);
            }

            Venta ganadora = await _ventas.BuscarPorPagoAsync(pago.IdPago)
                ?? throw new DominioException("La reserva ya fue vendida con otro pago");
            return Repetida(ganadora, pago);
        }
        finally
        {
            _candado.Liberar();
        }
    }

    private static ResultadoDeVenta Repetida(Venta existente, PagoAcreditado pago)
    {
        if (existente.IdReserva != pago.IdReserva)
        {
            throw new DominioException("El pago ya generó la venta de otra reserva");
        }

        return new ResultadoDeVenta(existente.Id, Nueva: false);
    }

    // La venta es del momento en que se acreditó el pago, aunque el aviso llegue tarde por reintentos.
    // La base guarda segundos: se truncan acá para que el evento y la fila digan lo mismo.
    private static DateTime FechaDeVenta(DateTime acreditadoEn)
    {
        DateTime utc = acreditadoEn.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(acreditadoEn, DateTimeKind.Utc)
            : acreditadoEn.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    // Va en el comprobante de venta (SC1). Una reserva confirmada impide dar de baja su modelo, así
    // que el modelo existe; si no, el comprobante sale igual, sin descripción.
    private async Task<string> DescripcionDelModeloAsync(Reserva reserva)
    {
        return reserva.ModeloId is int idModelo && await _modelos.BuscarPorIdAsync(idModelo) is VehiculoModelo modelo
            ? modelo.Datos.Descripcion
            : string.Empty;
    }
}
