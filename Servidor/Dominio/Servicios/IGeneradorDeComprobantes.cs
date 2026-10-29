using Servidor.Dominio.Entidades;

namespace Servidor.Dominio.Servicios;

// Puerto de salida del comprobante de una reserva aprobada. El dominio no sabe dónde se escribe.
public interface IGeneradorDeComprobantes
{
    Task GenerarAsync(DatosDeComprobante comprobante, CancellationToken token = default);

    // Revisa una vuelta del historial, conservando entre ejecuciones dónde continuar.
    Task RecuperarAsync(IReadOnlyList<DatosDeComprobante> comprobantes, CancellationToken token = default);
}
