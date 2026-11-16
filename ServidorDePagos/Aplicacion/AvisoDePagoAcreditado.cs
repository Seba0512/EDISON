using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Aplicacion;

// Cuerpo del webhook pago.acreditado (§8.3). Lo que SP necesita para registrar la venta y, si el
// comprador la dio, la URL a la que avisará el servidor de comprobantes (SC3).
public sealed record AvisoDePagoAcreditado(
    Guid IdPago,
    Guid IdReserva,
    string Usuario,
    decimal Importe,
    DateTime AcreditadoEn,
    string? UrlWebhookComprobante)
{
    public static AvisoDePagoAcreditado De(Pago pago)
    {
        pago.ExigirQueSePuedaNotificar();
        return new AvisoDePagoAcreditado(pago.Id, pago.IdReserva, pago.Usuario,
            SinCerosDeMas(pago.Importe), pago.Procesado!.Value, pago.UrlWebhook);
    }

    // La base devuelve 52000.00 y el JSON lo escribiría así. Los precios son enteros (§6), así que
    // se manda 52000, que se lee igual como decimal o como entero del otro lado.
    private static decimal SinCerosDeMas(decimal importe)
    {
        return importe / 1.000000000000000000000000000000000m;
    }
}
