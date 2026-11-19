using Servidor.Dominio.Entidades;

namespace Servidor.Dominio.Repositorios;

// Puerto de persistencia de reservas. Crear y cambiar de estado dejan una actividad en el
// historial (o ninguna, en un rechazo), y se guardan juntas en una transacción.
public interface IRepositorioDeReservas
{
    Task AgregarAsync(Reserva reserva, Actividad actividad);

    Task<Reserva?> BuscarAsync(Guid idReserva);

    // La primera aprobación asigna también su número por usuario/modelo, en la misma transacción.
    // BuscarAsync devuelve el snapshot persistido, incluido ese número. Cancelar no lo cambia.
    Task ActualizarEstadoAsync(Reserva reserva, Actividad? actividad);

    // Solo el pago en curso: marcarlo o liberarlo no cambia el estado ni deja actividad.
    Task ActualizarPagoEnCursoAsync(Reserva reserva);

    Task<IReadOnlyList<Reserva>> ListarDeAsync(string nombreUsuario);

    Task<IReadOnlyList<Reserva>> ListarPendientesAsync();

    // Incluye canceladas y vendidas: conservan su aprobación histórica. No modifica estados.
    Task<IReadOnlyList<Reserva>> ListarParaComprobantesAsync(CancellationToken token = default);

    // Confirmadas más vendidas: una unidad vendida sigue ocupando stock.
    Task<int> ContarConfirmadasAsync(int idModelo);

    // Pendientes, confirmadas y vendidas.
    Task<int> ContarActivasAsync(int idModelo);
}
