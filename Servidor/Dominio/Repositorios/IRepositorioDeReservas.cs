using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;

namespace Servidor.Dominio.Repositorios;

// Puerto de persistencia de reservas. Crear y cambiar de estado dejan una actividad en el
// historial (o ninguna, en un rechazo), y se guardan juntas en una transacción.
public interface IRepositorioDeReservas
{
    Task AgregarAsync(Reserva reserva, Actividad actividad);

    Task<Reserva?> BuscarAsync(Guid idReserva);

    // La primera aprobación asigna también su número por usuario/modelo, en la misma transacción.
    // BuscarAsync devuelve el snapshot persistido, incluido ese número. Cancelar no lo cambia.
    // Los eventos van a la outbox en la misma transacción que el cambio de estado (SP2).
    Task ActualizarEstadoAsync(Reserva reserva, Actividad? actividad,
        IReadOnlyCollection<EventoDeIntegracion>? eventos = null);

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
