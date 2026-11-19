using Contratos.Principal;
using Grpc.Core;
using Servidor.Dominio.Servicios;

namespace Servidor.Grpc;

// Catálogo público (CWP2): lo consultan el servidor web y el cliente administrativo. Incluye los
// modelos agotados para que su precio y su disponibilidad en cero se sigan viendo.
internal sealed class CatalogoGrpc : Catalogo.CatalogoBase
{
    private readonly ServicioDeModelos _modelos;

    public CatalogoGrpc(ServicioDeModelos modelos)
    {
        _modelos = modelos;
    }

    public override async Task<ListaDeModelos> ListarModelos(FiltroCatalogo filtro, ServerCallContext contexto)
    {
        ListaDeModelos lista = new();
        lista.Modelos.AddRange((await _modelos.ListarCatalogoAsync(filtro.Texto)).Select(TraduccionGrpc.AModelo));
        return lista;
    }

    public override async Task<ModeloGrpc> ObtenerModelo(NombreDeModelo nombre, ServerCallContext contexto)
    {
        string modelo = TraduccionGrpc.LeerObligatorio(nombre.Nombre, "nombre");
        return TraduccionGrpc.AModelo(await _modelos.ConsultarLecturaAsync(modelo));
    }
}
