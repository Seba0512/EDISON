using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace ServidorDePagos.Api;

// El usuario sale siempre del token, nunca del cuerpo (§8.2). La política por defecto exige el
// claim "sub" (ver Program), así que en un endpoint con [Authorize] siempre está.
internal static class UsuarioDelToken
{
    public static string Usuario(this ClaimsPrincipal principal)
    {
        return principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? throw new InvalidOperationException("El token autenticado no tiene el claim sub");
    }
}
