namespace ServidorDePagos.Dominio.Entidades;

// Lo que el servidor principal confirma al apartar una reserva para un pago (ReservarParaPago):
// de quién es, qué modelo y cuánto cuesta. El importe es el precio congelado de la reserva (SP1):
// el comprador no lo elige.
public sealed record ReservaAPagar(Guid IdReserva, string Usuario, string Modelo, decimal Importe);
