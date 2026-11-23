using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas.Api;

// CWP3 (§8.1): GET /ws/catalogo con upgrade a WebSocket. Público como el catálogo. Después del 101
// el servidor empuja un mensaje JSON por cada cambio de precio o disponibilidad.
internal static class CatalogoWebSocket
{
    public static void Mapear(WebApplication aplicacion)
    {
        aplicacion.Map("/ws/catalogo", AtenderAsync);
    }

    // La conexión se termina cuando el navegador cierra o cuando el servidor se apaga: si no, el
    // cierre ordenado del host esperaría a que cada navegador se vaya.
    private static async Task AtenderAsync(HttpContext contexto, CentralDeCatalogo central,
        IHostApplicationLifetime ciclo)
    {
        if (!contexto.WebSockets.IsWebSocketRequest)
        {
            await Results.Problem("Este recurso solo acepta conexiones WebSocket",
                statusCode: StatusCodes.Status400BadRequest, title: "Se esperaba un WebSocket").ExecuteAsync(contexto);
            return;
        }

        using CancellationTokenSource hastaElFinal = CancellationTokenSource.CreateLinkedTokenSource(
            contexto.RequestAborted, ciclo.ApplicationStopping);
        using System.Net.WebSockets.WebSocket socket = await contexto.WebSockets.AcceptWebSocketAsync();
        await central.AtenderAsync(socket, hastaElFinal.Token);
    }
}
