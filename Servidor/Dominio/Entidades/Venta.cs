using Servidor.Dominio.Excepciones;

namespace Servidor.Dominio.Entidades;

// Una reserva confirmada cuyo pago se acreditó. Se crea a partir de la reserva (Creador) y cobra
// siempre su precio reservado: un pago por otro importe no genera venta (SP1, sin pagos parciales).
public sealed class Venta
{
    public Guid Id { get; }

    public Guid IdReserva { get; }

    public Guid IdPago { get; }

    public string Comprador { get; }

    public string NombreModelo { get; }

    public decimal Importe { get; }

    public DateTime Fecha { get; }

    internal Venta(Reserva reserva, Guid idPago, decimal importeNotificado, DateTime fechaUtc)
    {
        if (importeNotificado != reserva.PrecioReservado)
        {
            throw new DominioException("El importe pagado no coincide con el precio de la reserva");
        }

        Id = Guid.NewGuid();
        IdReserva = reserva.Id;
        IdPago = idPago;
        Comprador = reserva.NombreSolicitante;
        NombreModelo = reserva.NombreModelo;
        Importe = reserva.PrecioReservado;
        Fecha = fechaUtc;
    }

    private Venta(Guid id, Guid idReserva, Guid idPago, string comprador, string nombreModelo,
        decimal importe, DateTime fecha)
    {
        Id = id;
        IdReserva = idReserva;
        IdPago = idPago;
        Comprador = comprador;
        NombreModelo = nombreModelo;
        Importe = importe;
        Fecha = fecha;
    }

    // Rehidrata una venta guardada. La fecha está en UTC: la base la devuelve sin zona.
    internal static Venta Restaurar(Guid id, Guid idReserva, Guid idPago, string comprador,
        string nombreModelo, decimal importe, DateTime fechaUtc)
    {
        return new Venta(id, idReserva, idPago, comprador, nombreModelo, importe,
            DateTime.SpecifyKind(fechaUtc, DateTimeKind.Utc));
    }
}
