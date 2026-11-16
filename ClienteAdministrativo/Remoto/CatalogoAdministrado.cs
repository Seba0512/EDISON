using Contratos.Principal;
using Grpc.Core;

namespace ClienteAdministrativo.Remoto;

// Indirección hacia los servicios Catalogo y Administracion del servidor principal (§6.1). El
// cambio de precio exige la metadata x-admin-token: el servidor la valida en un interceptor y
// responde Unauthenticated si falta o no coincide con su ADMIN_TOKEN.
internal sealed class CatalogoAdministrado
{
    public const string EncabezadoDeToken = "x-admin-token";

    private readonly Catalogo.CatalogoClient _catalogo;
    private readonly Administracion.AdministracionClient _administracion;
    private readonly string _token;

    public CatalogoAdministrado(Catalogo.CatalogoClient catalogo,
        Administracion.AdministracionClient administracion, string token)
    {
        _catalogo = catalogo;
        _administracion = administracion;
        _token = token;
    }

    public bool TieneToken => _token.Length > 0;

    // Filtro vacío: el contrato devuelve todos los modelos, también los agotados.
    public async Task<IReadOnlyList<ModeloGrpc>> ListarModelosAsync()
    {
        ListaDeModelos lista = await _catalogo.ListarModelosAsync(
            new FiltroCatalogo(), deadline: PlazoDeLlamada.Vencimiento());
        return lista.Modelos;
    }

    public async Task<ModeloGrpc> CambiarPrecioAsync(string modelo, long precioNuevo)
    {
        CambioDePrecio cambio = new() { Modelo = modelo, PrecioNuevo = precioNuevo };
        return await _administracion.CambiarPrecioAsync(
            cambio, EncabezadosDeAdministracion(), PlazoDeLlamada.Vencimiento());
    }

    private Metadata EncabezadosDeAdministracion() => new() { { EncabezadoDeToken, _token } };
}
