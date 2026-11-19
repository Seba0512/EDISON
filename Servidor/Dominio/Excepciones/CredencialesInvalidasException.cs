namespace Servidor.Dominio.Excepciones;

// Usuario inexistente o clave incorrecta, con el mismo mensaje para no revelar cuál de las dos.
// Hereda de DominioException para que el protocolo TCP no cambie; gRPC responde Unauthenticated.
public sealed class CredencialesInvalidasException : DominioException
{
    public CredencialesInvalidasException(string mensaje) : base(mensaje)
    {
    }
}
