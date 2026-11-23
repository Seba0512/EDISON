namespace ServidorDePagos.Aplicacion;

// Lo que pide el comprador al pagar, tal como llega por la API (§8.2). El usuario no viaja acá:
// sale siempre del token.
public sealed record PedidoDePago(Guid IdReserva, string? Tarjeta, string? UrlWebhook);
