using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;

namespace Servidor.Dominio.Repositorios;

public sealed record ModeloConConfirmadas(VehiculoModelo Modelo, int Confirmadas);

// Puerto de persistencia de modelos. Las operaciones que además dejan una actividad en el
// historial reciben la actividad, así la implementación puede guardar las dos cosas en una
// sola transacción, junto con los eventos de integración que produce el cambio (outbox, SP2).
public interface IRepositorioDeModelos
{
    Task<VehiculoModelo?> BuscarPorNombreAsync(string nombreModelo);

    Task<VehiculoModelo?> BuscarPorIdAsync(int idModelo);

    Task<IReadOnlyList<ModeloConConfirmadas>> ListarAsync();

    // Asigna el Id que le dio la base al modelo.
    Task AgregarAsync(VehiculoModelo modelo, Actividad actividad, string nombreUsuario,
        IReadOnlyCollection<EventoDeIntegracion>? eventos = null);

    // Sin actividad ni usuario cuando el cambio no lo hace un usuario (cambio de precio administrativo).
    Task ActualizarAsync(VehiculoModelo modelo, Actividad? actividad, string? nombreUsuario,
        IReadOnlyCollection<EventoDeIntegracion>? eventos = null);

    Task EliminarAsync(VehiculoModelo modelo, Actividad actividad, string nombreUsuario,
        IReadOnlyCollection<EventoDeIntegracion>? eventos = null);
}

public static class RepositorioDeModelosExtensiones
{
    // RecursoInexistenteException hereda de DominioException: el protocolo TCP responde igual que
    // antes y gRPC lo traduce a NotFound (404 en la web) en lugar de FailedPrecondition (409).
    public static async Task<VehiculoModelo> ObtenerAsync(
        this IRepositorioDeModelos repositorio, string nombreModelo)
    {
        string nombre = nombreModelo?.Trim() ?? string.Empty;
        return await repositorio.BuscarPorNombreAsync(nombre)
            ?? throw new RecursoInexistenteException($"No existe el modelo {nombre}");
    }
}
