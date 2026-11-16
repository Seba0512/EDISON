namespace ServidorDePagos.Dominio.Entidades;

// Lo que aporta el comprador al pagar: la tarjeta ya validada y, si quiere, la URL a la que el
// servidor de comprobantes avisará cuando genere el comprobante (SC3).
public sealed record DatosDelPago(Tarjeta Tarjeta, string? UrlWebhook);
