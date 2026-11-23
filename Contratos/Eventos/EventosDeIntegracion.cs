namespace Contratos.Eventos;

// Nombres del exchange y routing keys (§7.4). Cada consumidor se suscribe solo a las claves que le
// interesan (SP2), así que un nombre mal escrito acá deja a alguien sin eventos: por eso viven en
// un único lugar compartido.
public static class RutasDeEventos
{
    public const string Exchange = "edison.eventos";
    public const string ExchangeMuertos = "edison.dlx";
    public const string ReservaConfirmada = "reserva.confirmada";
    public const string ReservaCancelada = "reserva.cancelada";
    public const string VentaRegistrada = "venta.registrada";
    public const string ModeloActualizado = "modelo.actualizado";
    public const string ModeloEliminado = "modelo.eliminado";
    public const string TodosLosModelos = "modelo.*";
}

// Cuerpos de los eventos (§7.4). Son estructuras de datos inmutables: viajan serializadas en JSON
// camelCase (FormatoDeEvento) y las fechas van siempre en UTC.

public sealed record ReservaConfirmada(Guid IdReserva, string Usuario, string Modelo,
    decimal PrecioReservado, DateTime Fecha);

public sealed record ReservaCancelada(Guid IdReserva, string Usuario, string Modelo,
    bool EstabaConfirmada, DateTime Fecha);

public sealed record VentaRegistrada(Guid IdVenta, Guid IdReserva, Guid IdPago, string Usuario,
    string Modelo, string DescripcionModelo, decimal Importe, DateTime Fecha, string? UrlWebhook);

public sealed record ModeloActualizado(string Modelo, decimal Precio, int StockTotal,
    int Disponibles, DateTime Fecha);

public sealed record ModeloEliminado(string Modelo, DateTime Fecha);
