using Grpc.Core;
using Microsoft.AspNetCore.Diagnostics;

namespace ServidorWebDeVentas.Api;

// Traduce a ProblemDetails, en un solo lugar, los errores de los servidores remotos: los códigos
// gRPC del principal según la §6.3 y la caída del servidor de pagos. Lo demás es una falla
// interna: se loguea y se responde 500 sin detalles (R1, §17).
internal sealed class ManejadorDeErrores : IExceptionHandler
{
    private static readonly Dictionary<StatusCode, Traduccion> CodigosDelPrincipal = new()
    {
        [StatusCode.InvalidArgument] = new(StatusCodes.Status400BadRequest, "Datos inválidos", true),
        [StatusCode.Unauthenticated] = new(StatusCodes.Status401Unauthorized, "Credenciales incorrectas", true),
        [StatusCode.PermissionDenied] = new(StatusCodes.Status403Forbidden, "Acceso denegado", true),
        [StatusCode.NotFound] = new(StatusCodes.Status404NotFound, "No encontrado", true),
        [StatusCode.FailedPrecondition] = new(StatusCodes.Status409Conflict, "Conflicto", true),
        [StatusCode.Unavailable] = new(StatusCodes.Status503ServiceUnavailable, "Servidor principal no disponible", false),
        [StatusCode.DeadlineExceeded] = new(StatusCodes.Status503ServiceUnavailable, "Servidor principal no disponible", false)
    };

    private static readonly Traduccion PagosNoDisponible =
        new(StatusCodes.Status503ServiceUnavailable, "Servidor de pagos no disponible", false);

    private static readonly Traduccion ErrorInterno =
        new(StatusCodes.Status500InternalServerError, "Error interno", false);

    private readonly ILogger<ManejadorDeErrores> _registro;

    public ManejadorDeErrores(ILogger<ManejadorDeErrores> registro)
    {
        _registro = registro;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext contexto, Exception error, CancellationToken token)
    {
        Traduccion traduccion = Traducir(error, contexto.RequestAborted);
        if (traduccion.Estado >= StatusCodes.Status500InternalServerError)
        {
            _registro.LogError(error, "Error al atender {Ruta}", contexto.Request.Path);
        }

        string? detalle = traduccion.MostrarDetalle && error is RpcException remoto ? remoto.Status.Detail : null;
        await Results.Problem(detalle, statusCode: traduccion.Estado, title: traduccion.Titulo).ExecuteAsync(contexto);
        return true;
    }

    // Un timeout del HttpClient llega como TaskCanceledException sin que el navegador haya cortado.
    private static Traduccion Traducir(Exception error, CancellationToken pedidoCortado)
    {
        if (error is RpcException remoto)
        {
            return CodigosDelPrincipal.GetValueOrDefault(remoto.StatusCode, ErrorInterno);
        }

        if (error is BadHttpRequestException pedidoInvalido)
        {
            return new Traduccion(pedidoInvalido.StatusCode, "Pedido inválido", false);
        }

        bool pagosNoResponde = error is HttpRequestException
            || (error is TaskCanceledException && !pedidoCortado.IsCancellationRequested);
        return pagosNoResponde ? PagosNoDisponible : ErrorInterno;
    }

    private sealed record Traduccion(int Estado, string Titulo, bool MostrarDetalle);
}
