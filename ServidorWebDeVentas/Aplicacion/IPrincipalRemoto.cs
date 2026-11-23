namespace ServidorWebDeVentas.Aplicacion;

// Un modelo del catálogo tal como lo muestra la web (CWP2, §8.1).
public sealed record ModeloDelCatalogo(
    string Nombre,
    string Descripcion,
    long Precio,
    int StockTotal,
    int Disponibles,
    DateTime? FechaEntrega);

// Una reserva del usuario autenticado (CWP4, §8.1): las Confirmadas son las que se pueden pagar.
public sealed record ReservaDelUsuario(
    Guid IdReserva,
    string Modelo,
    string Estado,
    long PrecioReservado,
    Guid? IdPagoEnCurso);

// Lo que el canal web necesita del servidor principal (Indirección): los endpoints no saben que del
// otro lado hay gRPC. Los errores llegan como RpcException y los traduce ManejadorDeErrores.
public interface IPrincipalRemoto
{
    // CWP1: misma regla y mismo historial que el login de consola. Devuelve el nombre de usuario.
    Task<string> AutenticarAsync(string usuario, string clave, CancellationToken token);

    // CWP2: incluye los agotados (disponibles = 0), para que la web los muestre así.
    Task<IReadOnlyList<ModeloDelCatalogo>> ListarModelosAsync(string? texto, CancellationToken token);

    Task<ModeloDelCatalogo> ObtenerModeloAsync(string nombre, CancellationToken token);

    // Estado vacío = todas.
    Task<IReadOnlyList<ReservaDelUsuario>> ListarReservasAsync(string usuario, string? estado,
        CancellationToken token);
}
