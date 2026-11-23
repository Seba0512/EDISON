using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Api;

// Cuerpos JSON de la API (§8.2). Son estructuras de datos sin comportamiento: el dominio no se
// serializa directo, así un cambio interno no rompe el contrato con el servidor web ni con Postman.

public sealed record PedidoDePagoHttp(Guid IdReserva, string? Tarjeta, string? UrlWebhook)
{
    public PedidoDePago APedido()
    {
        return new PedidoDePago(IdReserva, Tarjeta, UrlWebhook);
    }
}

public sealed record PagoRegistradoHttp(Guid Id, EstadoDePago Estado, decimal Importe)
{
    public static PagoRegistradoHttp De(Pago pago)
    {
        return new PagoRegistradoHttp(pago.Id, pago.Estado, pago.Importe);
    }
}

public sealed record PagoHttp(
    Guid Id,
    Guid IdReserva,
    string Usuario,
    string Modelo,
    decimal Importe,
    EstadoDePago Estado,
    string? MotivoRechazo,
    string TarjetaUltimos4,
    DateTime Creado,
    DateTime? Procesado,
    DateTime? Notificado)
{
    public static PagoHttp De(Pago pago)
    {
        LecturaDePago lectura = pago.TomarLectura();
        return new PagoHttp(lectura.Id, lectura.IdReserva, lectura.Usuario, lectura.Modelo,
            lectura.Importe, lectura.Estado, lectura.MotivoDeRechazo, lectura.TarjetaUltimos4,
            lectura.Creado, lectura.Procesado, lectura.Notificado);
    }

    public static IReadOnlyList<PagoHttp> De(IEnumerable<Pago> pagos)
    {
        return pagos.Select(De).ToList();
    }
}
