namespace ServidorDePagos.Dominio.Excepciones;

// Una regla del pago no se cumple en el estado actual (pagar dos veces, resolver un pago ya
// resuelto). La API REST la responde como conflicto.
public class DominioException : Exception
{
    public DominioException(string mensaje) : base(mensaje)
    {
    }

    public DominioException(string mensaje, Exception causaOriginal) : base(mensaje, causaOriginal)
    {
    }
}
