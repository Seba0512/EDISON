using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Dominio.Repositorios;

// Avisos al servidor principal (SGP4). Las filas las crea IRepositorioDePagos al acreditar un pago,
// en la misma transacción; acá solo se consultan y se actualizan (ISP: el procesador de pagos no
// necesita nada de esto).
public interface IRepositorioDeNotificaciones
{
    // Las que no se enviaron y ya les toca un intento, de la más vieja a la más nueva.
    Task<IReadOnlyList<NotificacionPendiente>> ListarVencidasAsync(DateTime ahora, CancellationToken token = default);

    // La notificación del pago si todavía no se envió.
    Task<NotificacionPendiente?> BuscarPendienteAsync(Guid idPago, CancellationToken token = default);

    Task MarcarEnviadaAsync(Guid idPago, DateTime enviado, CancellationToken token = default);

    Task ReprogramarAsync(NotificacionPendiente notificacion, DateTime proximoEnvio, string error,
        CancellationToken token = default);

    // SP la rechazó (401, 409): no se reintenta sola.
    Task DescartarAsync(Guid idPago, string error, CancellationToken token = default);

    // Reenvío manual: la vuelve a dejar pendiente desde cero, aunque ya se hubiera enviado (SP3).
    Task ProgramarAhoraAsync(Guid idPago, DateTime ahora, CancellationToken token = default);
}
