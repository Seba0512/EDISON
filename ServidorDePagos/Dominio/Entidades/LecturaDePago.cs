namespace ServidorDePagos.Dominio.Entidades;

// Foto inmutable de un pago para quien lo muestra o lo guarda (API REST, repositorio). Las fechas
// están en UTC.
public sealed record LecturaDePago(
    Guid Id,
    Guid IdReserva,
    string Comprador,
    decimal Importe,
    string UltimosDigitosDeTarjeta,
    EstadoDePago Estado,
    string? MotivoDeRechazo,
    DateTime FechaDeRegistro,
    DateTime? FechaDeResolucion);
