namespace ServidorDePagos.Aplicacion;

// Cómo terminó un intento de entrega. Lo decide quien conoce HTTP; el caso de uso solo decide qué
// hacer: marcar enviada, reintentar más tarde o no insistir.
public sealed record ResultadoDeEntrega
{
    public bool Entregada { get; }

    public bool Reintentable { get; }

    public string Detalle { get; }

    private ResultadoDeEntrega(bool entregada, bool reintentable, string detalle)
    {
        Entregada = entregada;
        Reintentable = reintentable;
        Detalle = detalle;
    }

    public static ResultadoDeEntrega Exito()
    {
        return new ResultadoDeEntrega(true, false, string.Empty);
    }

    // SP contestó que no (401 firma inválida, 409 la reserva no se puede vender): reintentar
    // daría lo mismo.
    public static ResultadoDeEntrega Rechazo(string detalle)
    {
        return new ResultadoDeEntrega(false, false, detalle);
    }

    // SP o su base caídos, o no respondió a tiempo: vale la pena reintentar más tarde.
    public static ResultadoDeEntrega FallaTransitoria(string detalle)
    {
        return new ResultadoDeEntrega(false, true, detalle);
    }
}

// El webhook del servidor principal (§8.3) visto desde el caso de uso (Indirección): no sabe de
// HTTP, ni de la firma, ni de cabeceras.
public interface IWebhookDelPrincipal
{
    Task<ResultadoDeEntrega> EnviarAsync(AvisoDePagoAcreditado aviso, CancellationToken token);
}
