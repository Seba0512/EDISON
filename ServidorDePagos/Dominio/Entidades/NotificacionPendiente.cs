namespace ServidorDePagos.Dominio.Entidades;

// Un aviso de pago acreditado que el servidor principal todavía no aceptó, con los intentos que
// lleva. La espera entre intentos la decide PoliticaDeReintentos.
public sealed record NotificacionPendiente(Guid IdPago, int Intentos)
{
    public NotificacionPendiente ConOtroIntento()
    {
        return this with { Intentos = Intentos + 1 };
    }
}
