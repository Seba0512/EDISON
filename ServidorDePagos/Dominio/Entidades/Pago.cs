using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;

namespace ServidorDePagos.Dominio.Entidades;

// Un intento de pagar una reserva confirmada por su precio completo (no hay pagos parciales).
// Nace Pendiente y se resuelve una sola vez, Acreditado o Rechazado, según la regla de
// aprobación vigente (SGP2). Que la reserva se pueda pagar lo decide el servidor principal antes
// de crearlo (SGP1); acá solo se exige que lo que confirmó sea coherente.
public sealed class Pago
{
    public Guid Id { get; }

    public Guid IdReserva { get; }

    public string Comprador { get; }

    public decimal Importe { get; }

    public Tarjeta Tarjeta { get; }

    public EstadoDePago Estado { get; private set; }

    // Solo tiene valor si el pago se rechazó.
    public string? MotivoDeRechazo { get; private set; }

    public DateTime FechaDeRegistro { get; }

    public DateTime? FechaDeResolucion { get; private set; }

    public bool EstaPendiente => Estado == EstadoDePago.Pendiente;

    private Pago(Guid id, ReservaAPagar reserva, Tarjeta tarjeta, DateTime fechaDeRegistro)
    {
        Id = id;
        IdReserva = reserva.IdReserva;
        Comprador = reserva.Comprador;
        Importe = reserva.Importe;
        Tarjeta = tarjeta;
        Estado = EstadoDePago.Pendiente;
        FechaDeRegistro = fechaDeRegistro;
    }

    // El id lo elige quien registra antes de crearlo: con ese mismo id aparta la reserva en el
    // servidor principal, así un reintento no deja dos pagos en curso.
    public static Pago Registrar(Guid id, ReservaAPagar reserva, Tarjeta tarjeta)
    {
        ExigirIdentificador(id, "El identificador del pago no es válido");
        ExigirIdentificador(reserva.IdReserva, "El identificador de la reserva no es válido");
        if (string.IsNullOrWhiteSpace(reserva.Comprador))
        {
            throw new DatosInvalidosException("El pago necesita un comprador");
        }

        if (reserva.Importe <= 0)
        {
            throw new DatosInvalidosException("El importe del pago debe ser mayor que cero");
        }

        return new Pago(id, reserva with { Comprador = reserva.Comprador.Trim() }, tarjeta,
            DateTime.UtcNow);
    }

    // Rehidrata un pago guardado. Las fechas están en UTC: la base las devuelve sin zona.
    internal static Pago Restaurar(LecturaDePago lectura)
    {
        Pago pago = new(lectura.Id,
            new ReservaAPagar(lectura.IdReserva, lectura.Comprador, lectura.Importe),
            Tarjeta.Restaurar(lectura.UltimosDigitosDeTarjeta),
            DateTime.SpecifyKind(lectura.FechaDeRegistro, DateTimeKind.Utc))
        {
            Estado = lectura.Estado,
            MotivoDeRechazo = lectura.MotivoDeRechazo
        };
        pago.FechaDeResolucion = lectura.FechaDeResolucion is DateTime fecha
            ? DateTime.SpecifyKind(fecha, DateTimeKind.Utc)
            : null;
        return pago;
    }

    public bool FueHechoPor(string nombreUsuario)
    {
        return Comprador.Equals(nombreUsuario?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public bool SePagaConTarjetaTerminadaEn(string digitos)
    {
        return Tarjeta.TerminaEn(digitos);
    }

    // SGP2: la regla decide y el pago aplica el resultado. Resolver dos veces es un error: el
    // primer resultado es el que se notificó o se va a notificar.
    public void Resolver(IReglaDeAprobacion regla)
    {
        if (!EstaPendiente)
        {
            throw new DominioException($"El pago ya fue resuelto y está {Estado}");
        }

        ResultadoDeAprobacion resultado = regla.Evaluar(this);
        Estado = resultado.Aprobado ? EstadoDePago.Acreditado : EstadoDePago.Rechazado;
        MotivoDeRechazo = resultado.MotivoDeRechazo;
        FechaDeResolucion = DateTime.UtcNow;
    }

    public LecturaDePago TomarLectura()
    {
        return new LecturaDePago(Id, IdReserva, Comprador, Importe, Tarjeta.UltimosDigitos, Estado,
            MotivoDeRechazo, FechaDeRegistro, FechaDeResolucion);
    }

    private static void ExigirIdentificador(Guid id, string mensaje)
    {
        if (id == Guid.Empty)
        {
            throw new DatosInvalidosException(mensaje);
        }
    }
}
