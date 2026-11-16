namespace ServidorDePagos.Dominio.Reglas;

// Lo que decide una regla de aprobación. Un rechazo siempre lleva su motivo, para que el comprador
// sepa por qué y pueda volver a pagar con otra tarjeta.
public sealed record ResultadoDeAprobacion
{
    public bool Aprobado { get; }

    public string? MotivoDeRechazo { get; }

    private ResultadoDeAprobacion(bool aprobado, string? motivoDeRechazo)
    {
        Aprobado = aprobado;
        MotivoDeRechazo = motivoDeRechazo;
    }

    public static ResultadoDeAprobacion Aprobacion()
    {
        return new ResultadoDeAprobacion(true, null);
    }

    public static ResultadoDeAprobacion Rechazo(string motivo)
    {
        if (string.IsNullOrWhiteSpace(motivo))
        {
            throw new ArgumentException("Un rechazo necesita su motivo", nameof(motivo));
        }

        return new ResultadoDeAprobacion(false, motivo.Trim());
    }
}
