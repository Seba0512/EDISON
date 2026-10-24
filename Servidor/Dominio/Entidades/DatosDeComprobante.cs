namespace Servidor.Dominio.Entidades;

// Lectura inmutable de una aprobación. No depende del estado actual de la reserva ni del modelo.
public sealed record DatosDeComprobante(
    Guid IdReserva,
    string NombreSolicitante,
    string NombreModelo,
    decimal Precio,
    DateTime FechaSolicitud,
    DateTime FechaAprobacion,
    long? NumeroComprobante = null);
