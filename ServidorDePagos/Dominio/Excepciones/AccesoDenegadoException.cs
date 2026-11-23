namespace ServidorDePagos.Dominio.Excepciones;

// El pago o la reserva existen pero son de otro usuario. La API responde 403.
public sealed class AccesoDenegadoException : DominioException
{
    public AccesoDenegadoException(string mensaje) : base(mensaje)
    {
    }

    public AccesoDenegadoException(string mensaje, Exception causaOriginal) : base(mensaje, causaOriginal)
    {
    }
}
