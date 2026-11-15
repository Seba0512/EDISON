namespace Servidor.Dominio.Excepciones;

// El recurso existe pero es de otro usuario. Hereda de DominioException por la misma razón que
// RecursoInexistenteException: el protocolo TCP no cambia y gRPC/REST responden "prohibido".
public sealed class AccesoDenegadoException : DominioException
{
    public AccesoDenegadoException(string mensaje) : base(mensaje)
    {
    }
}
