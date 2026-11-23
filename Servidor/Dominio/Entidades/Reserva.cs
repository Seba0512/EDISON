using Servidor.Dominio.Excepciones;

namespace Servidor.Dominio.Entidades;

public enum EstadoDeReserva
{
    Pendiente,
    Confirmada,
    Rechazada,
    Cancelada,
    Vendida
}

public sealed record LecturaDeReserva(
    Guid Id,
    string NombreModelo,
    EstadoDeReserva Estado,
    DateTime FechaCreacion,
    DateTime UltimaActualizacion,
    string NombreSolicitante,
    decimal PrecioReservado,
    Guid? IdPagoEnCurso);

// Las transiciones las coordinan los servicios bajo el candado global. Pendiente puede confirmarse,
// rechazarse o cancelarse. Confirmada puede cancelarse (sin pago en curso) o venderse. Rechazada,
// Cancelada y Vendida son finales.
// Guarda el nombre del modelo y no una referencia: sigue mostrándose aunque el modelo se dé de baja.
public class Reserva
{
    public Guid Id { get; }

    public string NombreSolicitante { get; }

    // Null cuando el modelo fue dado de baja (la base lo deja en NULL).
    public int? ModeloId { get; }

    public string NombreModelo { get; }

    public EstadoDeReserva Estado { get; private set; }

    public DateTime FechaCreacion { get; }

    public DateTime UltimaActualizacion { get; private set; }

    // Precio del modelo al momento de pedir la reserva. Lo que cueste después no la afecta (SP1).
    public decimal PrecioReservado { get; }

    // Pago registrado y todavía sin resolver. Mientras exista, la reserva no se puede cancelar.
    public Guid? IdPagoEnCurso { get; private set; }

    public decimal? PrecioAprobado { get; private set; }

    public DateTime? FechaAprobacion { get; private set; }

    // Permanente desde la aprobación. Null identifica comprobantes anteriores a la numeración.
    public long? NumeroComprobante { get; private set; }

    public DatosDeComprobante? TomarDatosDeComprobante()
    {
        return PrecioAprobado is > 0 && FechaAprobacion is DateTime aprobacion
            ? new DatosDeComprobante(Id, NombreSolicitante, NombreModelo, PrecioAprobado.Value,
                FechaCreacion, aprobacion, NumeroComprobante)
            : null;
    }

    internal Reserva(Usuario solicitante, VehiculoModelo modelo)
    {
        Id = Guid.NewGuid();
        NombreSolicitante = solicitante.NombreUsuario;
        ModeloId = modelo.Id;
        NombreModelo = modelo.Nombre;
        PrecioReservado = modelo.Datos.Precio;
        Estado = EstadoDeReserva.Pendiente;
        FechaCreacion = DateTime.UtcNow;
        UltimaActualizacion = FechaCreacion;
    }

    private Reserva(
        Guid id,
        string nombreSolicitante,
        int? modeloId,
        string nombreModelo,
        EstadoDeReserva estado,
        DateTime fechaCreacion,
        DateTime ultimaActualizacion,
        decimal precioReservado)
    {
        Id = id;
        NombreSolicitante = nombreSolicitante;
        ModeloId = modeloId;
        NombreModelo = nombreModelo;
        Estado = estado;
        FechaCreacion = fechaCreacion;
        UltimaActualizacion = ultimaActualizacion;
        PrecioReservado = precioReservado;
    }

    // Rehidrata una reserva guardada. Las fechas están en UTC: la base las devuelve sin zona.
    internal static Reserva Restaurar(
        Guid id,
        string nombreSolicitante,
        int? modeloId,
        string nombreModelo,
        EstadoDeReserva estado,
        DateTime fechaCreacion,
        DateTime ultimaActualizacion,
        decimal? precioAprobado = null,
        DateTime? fechaAprobacion = null,
        long? numeroComprobante = null,
        decimal precioReservado = 0,
        Guid? idPagoEnCurso = null)
    {
        Reserva reserva = new Reserva(
            id,
            nombreSolicitante,
            modeloId,
            nombreModelo,
            estado,
            DateTime.SpecifyKind(fechaCreacion, DateTimeKind.Utc),
            DateTime.SpecifyKind(ultimaActualizacion, DateTimeKind.Utc),
            precioReservado);
        reserva.IdPagoEnCurso = idPagoEnCurso;
        reserva.PrecioAprobado = precioAprobado;
        reserva.NumeroComprobante = numeroComprobante;
        reserva.FechaAprobacion = fechaAprobacion is DateTime fecha
            ? DateTime.SpecifyKind(fecha, DateTimeKind.Utc)
            : null;
        return reserva;
    }

    public bool EstaPendiente => Estado == EstadoDeReserva.Pendiente;

    // Una unidad vendida sigue ocupando stock.
    public bool EstaActiva => Estado is EstadoDeReserva.Pendiente or EstadoDeReserva.Confirmada
        or EstadoDeReserva.Vendida;

    public string NombreDelModelo()
    {
        return NombreModelo;
    }

    public bool FueHechaPor(string nombreUsuario)
    {
        return NombreSolicitante.Equals(nombreUsuario?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public LecturaDeReserva TomarLectura()
    {
        return new LecturaDeReserva(
            Id, NombreModelo, Estado, FechaCreacion, UltimaActualizacion, NombreSolicitante,
            PrecioReservado, IdPagoEnCurso);
    }

    // Se aprueba con el precio de cuando se pidió, no con el vigente al vencer el plazo (SP1).
    internal void Confirmar()
    {
        ExigirQueEstePendiente("confirmar");
        PasarA(EstadoDeReserva.Confirmada);
        PrecioAprobado = PrecioReservado;
        FechaAprobacion = UltimaActualizacion;
    }

    internal void Rechazar()
    {
        ExigirQueEstePendiente("rechazar");
        PasarA(EstadoDeReserva.Rechazada);
    }

    internal void Cancelar()
    {
        if (Estado == EstadoDeReserva.Vendida || IdPagoEnCurso is not null)
        {
            throw new DominioException("La reserva tiene un pago asociado y no se puede cancelar");
        }

        if (Estado is EstadoDeReserva.Rechazada or EstadoDeReserva.Cancelada)
        {
            throw new DominioException($"No se puede cancelar una reserva {Estado}");
        }

        PasarA(EstadoDeReserva.Cancelada);
    }

    // SGP1: solo el dueño paga, solo una confirmada y de a un pago por vez. Repetir el mismo pago
    // no falla, así quien llama puede reintentar si se le cortó la respuesta.
    internal void ReservarParaPago(Guid idPago, string nombreUsuario)
    {
        ExigirIdDePago(idPago);
        if (!FueHechaPor(nombreUsuario))
        {
            throw new AccesoDenegadoException("Solo se pueden pagar las reservas propias");
        }

        if (IdPagoEnCurso == idPago)
        {
            return;
        }

        if (Estado != EstadoDeReserva.Confirmada)
        {
            throw new DominioException($"Solo se pueden pagar reservas confirmadas y esta está {Estado}");
        }

        if (IdPagoEnCurso is not null)
        {
            throw new DominioException("La reserva ya tiene un pago en curso");
        }

        IdPagoEnCurso = idPago;
    }

    // Pago rechazado: la reserva vuelve a poder pagarse o cancelarse. Si el pago no es el que está
    // en curso no hay nada que liberar, así un aviso repetido no rompe nada.
    internal void LiberarPago(Guid idPago)
    {
        if (IdPagoEnCurso == idPago)
        {
            IdPagoEnCurso = null;
        }
    }

    internal void RegistrarVenta(Guid idPago)
    {
        ExigirIdDePago(idPago);
        if (Estado != EstadoDeReserva.Confirmada)
        {
            throw new DominioException($"No se puede vender una reserva {Estado}");
        }

        if (IdPagoEnCurso != idPago)
        {
            throw new DominioException("El pago notificado no es el pago en curso de la reserva");
        }

        PasarA(EstadoDeReserva.Vendida);
        IdPagoEnCurso = null;
    }

    private static void ExigirIdDePago(Guid idPago)
    {
        if (idPago == Guid.Empty)
        {
            throw new DominioException("El identificador del pago no es válido");
        }
    }

    private void ExigirQueEstePendiente(string operacion)
    {
        if (Estado != EstadoDeReserva.Pendiente)
        {
            throw new DominioException($"No se puede {operacion} una reserva {Estado}");
        }
    }

    private void PasarA(EstadoDeReserva estadoNuevo)
    {
        Estado = estadoNuevo;
        UltimaActualizacion = DateTime.UtcNow;
    }
}
