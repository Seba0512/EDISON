namespace ServidorDePagos.Dominio.Entidades;

// Foto inmutable de un pago para quien lo muestra o lo guarda (API REST, repositorio). Las fechas
// están en UTC.
public sealed record LecturaDePago(
    Guid Id,
    Guid IdReserva,
    string Usuario,
    string Modelo,
    decimal Importe,
    string TarjetaUltimos4,
    EstadoDePago Estado,
    string? MotivoDeRechazo,
    string? UrlWebhook,
    DateTime Creado,
    DateTime? Procesado,
    DateTime? Notificado = null);
