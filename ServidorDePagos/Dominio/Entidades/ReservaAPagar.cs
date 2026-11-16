namespace ServidorDePagos.Dominio.Entidades;

// Lo que el servidor principal confirma al apartar una reserva para un pago: de quién es y cuánto
// cuesta. El importe es el precio congelado de la reserva (SP1); el comprador no lo elige.
public sealed record ReservaAPagar(Guid IdReserva, string Comprador, decimal Importe);
