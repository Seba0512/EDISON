using Contratos.Eventos;
using Contrato = Contratos.Eventos;
using Contratos.Mensajeria;
using Servidor.Dominio.Entidades;

namespace Servidor.Dominio.Eventos;

// Arma los eventos de integración (§7.4) a partir de las entidades del dominio. Es el único lugar
// que conoce los contratos de los mensajes: los servicios solo deciden cuándo se produce cada uno.
public static class FabricaDeEventos
{
    public static EventoDeIntegracion ReservaConfirmada(Reserva reserva)
        => Crear(RutasDeEventos.ReservaConfirmada, new Contrato.ReservaConfirmada(reserva.Id, reserva.NombreSolicitante,
            reserva.NombreModelo, reserva.PrecioReservado, reserva.UltimaActualizacion));

    // Las estadísticas solo descuentan la cancelación de una reserva que llegó a confirmarse.
    public static EventoDeIntegracion ReservaCancelada(Reserva reserva, bool estabaConfirmada)
        => Crear(RutasDeEventos.ReservaCancelada, new Contrato.ReservaCancelada(reserva.Id, reserva.NombreSolicitante,
            reserva.NombreModelo, estabaConfirmada, reserva.UltimaActualizacion));

    public static EventoDeIntegracion VentaRegistrada(Venta venta, string descripcionModelo, string? urlWebhook)
        => Crear(RutasDeEventos.VentaRegistrada, new Contrato.VentaRegistrada(venta.Id, venta.IdReserva, venta.IdPago,
            venta.Comprador, venta.NombreModelo, descripcionModelo, venta.Importe, venta.Fecha, urlWebhook));

    // Foto completa del modelo y no un delta: quien la recibe reemplaza lo que tenía, así un evento
    // repetido o perdido no deja la disponibilidad desfasada.
    public static EventoDeIntegracion ModeloActualizado(VehiculoModelo modelo, int confirmadas)
        => Crear(RutasDeEventos.ModeloActualizado, new Contrato.ModeloActualizado(modelo.Nombre, modelo.Datos.Precio,
            modelo.Stock, modelo.Stock - confirmadas, DateTime.UtcNow));

    public static EventoDeIntegracion ModeloEliminado(VehiculoModelo modelo)
        => Crear(RutasDeEventos.ModeloEliminado, new Contrato.ModeloEliminado(modelo.Nombre, DateTime.UtcNow));

    private static EventoDeIntegracion Crear<TEvento>(string ruta, TEvento evento)
        => new(Guid.NewGuid(), ruta, FormatoDeEvento.Serializar(evento), DateTime.UtcNow);
}
