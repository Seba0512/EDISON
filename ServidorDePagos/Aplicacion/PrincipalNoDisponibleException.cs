namespace ServidorDePagos.Aplicacion;

// El servidor principal no respondió o no respondió a tiempo. No es una regla de negocio que se
// incumpla: la API responde 503 y no se guarda nada.
public sealed class PrincipalNoDisponibleException : Exception
{
    public PrincipalNoDisponibleException(string mensaje, Exception causaOriginal)
        : base(mensaje, causaOriginal)
    {
    }
}
