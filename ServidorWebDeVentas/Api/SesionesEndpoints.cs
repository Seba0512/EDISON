using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas.Api;

public sealed record CredencialesHttp(string? Usuario, string? Clave);

// CWP1 (§8.1): login y logout stateless. El recurso es "sesiones": crear una es iniciar sesión.
internal static class SesionesEndpoints
{
    public static void Mapear(RouteGroupBuilder api)
    {
        api.MapPost("/sesiones", IniciarAsync);
        // Stateless: el servidor no guarda nada que borrar. El navegador descarta el token de
        // sessionStorage; el token sigue valiendo hasta que vence (no hay revocación, §13.7).
        api.MapDelete("/sesiones/actual", () => Results.NoContent()).RequireAuthorization();
    }

    // Las credenciales se validan contra SP por gRPC: mismos usuarios que el OB1/OB2 y el login
    // queda en su historial. Un 401 de SP llega como Unauthenticated y ManejadorDeErrores lo traduce.
    private static async Task<IResult> IniciarAsync(CredencialesHttp credenciales, IPrincipalRemoto principal,
        EmisorDeTokens emisor, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(credenciales.Usuario) || string.IsNullOrEmpty(credenciales.Clave))
        {
            return Results.Problem("Hay que indicar el usuario y la clave", statusCode: StatusCodes.Status400BadRequest,
                title: "Datos inválidos");
        }

        string usuario = await principal.AutenticarAsync(credenciales.Usuario.Trim(), credenciales.Clave, token);
        return Results.Created("/api/sesiones/actual", emisor.Emitir(usuario));
    }
}
