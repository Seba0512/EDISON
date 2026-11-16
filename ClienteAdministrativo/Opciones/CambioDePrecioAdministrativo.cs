using ClienteAdministrativo.Remoto;
using ClienteAdministrativo.Vistas;
using Contratos.Principal;

namespace ClienteAdministrativo.Opciones;

// Cambio de precio del catálogo en tiempo real: lista los modelos del servidor principal, pide el
// precio nuevo y lo aplica con Administracion.CambiarPrecio. El servidor publica después
// modelo.actualizado y la web lo muestra en vivo. Las reservas ya hechas conservan su precio (SP1).
internal sealed class CambioDePrecioAdministrativo
{
    private readonly CatalogoAdministrado _catalogo;

    public CambioDePrecioAdministrativo(CatalogoAdministrado catalogo)
    {
        _catalogo = catalogo;
    }

    public async Task EjecutarAsync()
    {
        if (!_catalogo.TieneToken)
        {
            Consola.Error("Falta la variable ADMIN_TOKEN: el cambio de precio no está disponible.");
            return;
        }

        ModeloGrpc? modelo = await ElegirModeloAsync();
        if (modelo is null)
            return;

        long? precio = LectorDeConsola.Leer<long>($"Precio nuevo de {modelo.Nombre}:", Formatos.Precio);
        if (precio is null)
            return;

        ModeloGrpc actualizado = await _catalogo.CambiarPrecioAsync(modelo.Nombre, precio.Value);
        Consola.Exito($"Precio de {actualizado.Nombre} actualizado: " +
                      $"${Formatos.Importe(modelo.Precio)} → ${Formatos.Importe(actualizado.Precio)}");
    }

    private async Task<ModeloGrpc?> ElegirModeloAsync()
    {
        IReadOnlyList<ModeloGrpc> modelos = await _catalogo.ListarModelosAsync();
        if (modelos.Count == 0)
        {
            Consola.Info("El catálogo no tiene modelos.");
            return null;
        }

        Presentadores.MostrarCatalogo(modelos);
        return SeleccionDeModelo.Elegir(modelos.Count) is int indice ? modelos[indice] : null;
    }
}
