namespace Servidor.Dominio.Excepciones;

// Hereda de DominioException para que el protocolo TCP la siga respondiendo igual; los canales
// nuevos (gRPC, REST) la distinguen para responder "no encontrado".
public sealed class RecursoInexistenteException : DominioException
{
    public RecursoInexistenteException(string mensaje) : base(mensaje)
    {
    }
}
