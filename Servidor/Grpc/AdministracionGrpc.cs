using Contratos.Principal;
using Grpc.Core;
using Servidor.Dominio.Servicios;

namespace Servidor.Grpc;

// Cambio de precio en tiempo real desde el cliente administrativo. Llega ya autorizado por
// InterceptorDeAdministracion; el cambio sale por la outbox y el catálogo web lo muestra sin
// refrescar (CWP3). Las reservas hechas conservan su precio (SP1).
internal sealed class AdministracionGrpc : Administracion.AdministracionBase
{
    private readonly ServicioDeModelos _modelos;

    public AdministracionGrpc(ServicioDeModelos modelos)
    {
        _modelos = modelos;
    }

    public override async Task<ModeloGrpc> CambiarPrecio(CambioDePrecio cambio, ServerCallContext contexto)
    {
        string modelo = TraduccionGrpc.LeerObligatorio(cambio.Modelo, "modelo");
        if (cambio.PrecioNuevo <= 0)
        {
            throw TraduccionGrpc.ArgumentoInvalido("El precio nuevo debe ser mayor a cero");
        }

        return TraduccionGrpc.AModelo(await _modelos.CambiarPrecioAdministrativoAsync(modelo, cambio.PrecioNuevo));
    }
}
