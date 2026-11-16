using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Dominio.Repositorios;

// Persistencia de los pagos (Variaciones Protegidas): el dominio y la API no saben que hay MySQL.
public interface IRepositorioDePagos
{
    // Falla con DominioException si la reserva ya tiene un pago pendiente o acreditado (SGP1).
    Task AgregarAsync(Pago pago, CancellationToken token = default);

    Task<Pago?> BuscarAsync(Guid idPago, CancellationToken token = default);

    // SGP3: los pagos de una reserva, del más viejo al más nuevo.
    Task<IReadOnlyList<Pago>> ListarDeReservaAsync(Guid idReserva, CancellationToken token = default);

    // CWP4: los pagos del comprador autenticado, del más nuevo al más viejo.
    Task<IReadOnlyList<Pago>> ListarDeCompradorAsync(string comprador, CancellationToken token = default);

    // Al arrancar se vuelven a encolar los pagos que quedaron sin resolver por un cierre.
    Task<IReadOnlyList<Guid>> ListarPendientesAsync(CancellationToken token = default);

    // Guarda el resultado solo si en la base el pago sigue pendiente; si otro ya lo resolvió,
    // falla con DominioException y queda el primer resultado.
    Task GuardarResolucionAsync(Pago pago, CancellationToken token = default);
}
