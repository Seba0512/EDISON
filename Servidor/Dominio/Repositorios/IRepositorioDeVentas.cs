using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;

namespace Servidor.Dominio.Repositorios;

// Puerto de persistencia de ventas. Registrar una venta toca varias cosas que tienen que quedar
// juntas: la venta, la reserva que pasa a Vendida, la actividad del comprador y el evento de la
// outbox. La implementación las guarda en una sola transacción.
public interface IRepositorioDeVentas
{
    Task<Venta?> BuscarPorPagoAsync(Guid idPago);

    // False si el pago o la reserva ya tenían una venta (las UNIQUE de la tabla): no se guarda nada.
    // Es la barrera de la base para SP3, por debajo del control que hace el servicio.
    Task<bool> RegistrarAsync(Venta venta, Reserva reservaVendida, Actividad actividad,
        IReadOnlyCollection<EventoDeIntegracion> eventos);
}
