using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas.Api;

// CWP2 (§8.1): el catálogo es público (supuesto documentado); las reservas son del usuario del token.
internal static class CatalogoEndpoints
{
    public static void Mapear(RouteGroupBuilder api)
    {
        api.MapGet("/modelos", (string? texto, IPrincipalRemoto principal, CancellationToken token)
            => principal.ListarModelosAsync(texto, token));
        api.MapGet("/modelos/{nombre}", (string nombre, IPrincipalRemoto principal, CancellationToken token)
            => principal.ObtenerModeloAsync(nombre, token));
        api.MapGet("/reservas", (string? estado, ClaimsPrincipal usuario, IPrincipalRemoto principal,
                CancellationToken token) => principal.ListarReservasAsync(Usuario(usuario), estado, token))
            .RequireAuthorization();
    }

    // El usuario sale siempre del token, nunca de un parámetro: nadie puede listar reservas ajenas.
    // La política por defecto exige el claim sub (Program), así que acá siempre está.
    public static string Usuario(ClaimsPrincipal principal)
    {
        return principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? throw new InvalidOperationException("El token autenticado no tiene el claim sub");
    }
}
