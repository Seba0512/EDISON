using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Dominio.Reglas;

// Strategy: cómo se decide si un pago se acredita. La simulación de hoy (SGP2) mira la tarjeta;
// una integración con un medio de pago real sería otra implementación, sin tocar Pago ni el
// procesamiento (Variaciones Protegidas, OCP).
public interface IReglaDeAprobacion
{
    ResultadoDeAprobacion Evaluar(Pago pago);
}
