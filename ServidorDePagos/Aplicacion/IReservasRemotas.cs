using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Aplicacion;

// Qué reserva apartar, para quién y con qué pago (gRPC Reservas.ReservarParaPago).
public sealed record PedidoDeReserva(Guid IdReserva, string Usuario, Guid IdPago);

// Las reservas viven en el servidor principal, que es el dueño del dato (Indirección): el caso de
// uso no sabe que del otro lado hay gRPC. Los errores llegan ya traducidos a excepciones de dominio
// (403, 404, 409) o a PrincipalNoDisponibleException (503).
public interface IReservasRemotas
{
    // SGP1: confirmada, del usuario y sin otro pago en curso. Devuelve el precio congelado.
    Task<ReservaAPagar> ReservarParaPagoAsync(PedidoDeReserva pedido, CancellationToken token);

    // El pago no prosperó: la reserva vuelve a poder pagarse o cancelarse.
    Task LiberarPagoAsync(Pago pago, CancellationToken token);
}
