namespace ServidorDePagos.Dominio.Entidades;

// Pendiente es el único estado que cambia. Acreditado y Rechazado son finales (SGP2): un pago
// rechazado no se reintenta, se registra otro.
public enum EstadoDePago
{
    Pendiente,
    Acreditado,
    Rechazado
}
