using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Dominio.Reglas;

// Simulación determinística (SGP2): toda tarjeta se acredita salvo las que terminan en 0000, que
// representan una tarjeta sin fondos. Así en la defensa se elige el resultado al escribir el número.
public sealed class AprobacionPorTarjeta : IReglaDeAprobacion
{
    public const string TerminacionRechazada = "0000";
    private const string MotivoSinFondos = "Fondos insuficientes";

    public ResultadoDeAprobacion Evaluar(Pago pago)
    {
        return pago.SePagaConTarjetaTerminadaEn(TerminacionRechazada)
            ? ResultadoDeAprobacion.Rechazo(MotivoSinFondos)
            : ResultadoDeAprobacion.Aprobacion();
    }
}
