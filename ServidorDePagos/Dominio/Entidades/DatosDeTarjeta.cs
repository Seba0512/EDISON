namespace ServidorDePagos.Dominio.Entidades;

// Lo que escribe el comprador en el formulario, tal cual llega. Solo vive mientras se valida: la
// Tarjeta que queda guardada no conserva ni el número completo ni el código de seguridad.
public sealed record DatosDeTarjeta(string Numero, string Vencimiento, string CodigoDeSeguridad);
