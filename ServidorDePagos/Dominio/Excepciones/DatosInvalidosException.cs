namespace ServidorDePagos.Dominio.Excepciones;

// Lo que mandó quien llama está mal formado (tarjeta, vencimiento, código). Hereda de
// DominioException para agruparlas, pero la API REST la distingue para responder 400 y no 409.
public sealed class DatosInvalidosException : DominioException
{
    public DatosInvalidosException(string mensaje) : base(mensaje)
    {
    }

    public DatosInvalidosException(string mensaje, Exception causaOriginal) : base(mensaje, causaOriginal)
    {
    }
}
