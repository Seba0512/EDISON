namespace ServidorDePagos.Dominio.Excepciones;

// El pago o la reserva no existen. Mismo criterio que en el servidor principal: hereda de
// DominioException y la API la distingue para responder 404.
public sealed class RecursoInexistenteException : DominioException
{
    public RecursoInexistenteException(string mensaje) : base(mensaje)
    {
    }

    public RecursoInexistenteException(string mensaje, Exception causaOriginal) : base(mensaje, causaOriginal)
    {
    }
}
