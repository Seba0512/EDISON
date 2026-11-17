using System.Net.Http.Headers;

namespace ServidorWebDeVentas.Infraestructura;

// Lo que respondió el servidor de pagos, para devolverlo igual al navegador.
public sealed record RespuestaDePagos(int Estado, string? TipoDeContenido, string? Ubicacion, byte[] Cuerpo);

// CWP4: el canal web no tiene lógica de pagos (BFF). Reenvía el pedido al servidor de pagos con el
// mismo Authorization: Bearer, y el usuario sale del token también allá (§8.2). Las respuestas,
// errores incluidos (ProblemDetails 400/403/404/409/503), vuelven tal cual.
public sealed class PagosRemotos
{
    public const string NombreDelCliente = "servidor-de-pagos";

    private readonly IHttpClientFactory _clientes;

    public PagosRemotos(IHttpClientFactory clientes)
    {
        _clientes = clientes;
    }

    public Task<RespuestaDePagos> ConsultarAsync(string ruta, string autorizacion, CancellationToken token)
    {
        return EnviarAsync(new HttpRequestMessage(HttpMethod.Get, ruta), autorizacion, token);
    }

    public Task<RespuestaDePagos> PublicarAsync(string ruta, string autorizacion, byte[] cuerpoJson,
        CancellationToken token)
    {
        HttpRequestMessage pedido = new(HttpMethod.Post, ruta) { Content = new ByteArrayContent(cuerpoJson) };
        pedido.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return EnviarAsync(pedido, autorizacion, token);
    }

    // Si el servidor de pagos no responde, la HttpRequestException (o el timeout) sigue de largo y
    // ManejadorDeErrores la responde 503.
    private async Task<RespuestaDePagos> EnviarAsync(HttpRequestMessage pedido, string autorizacion,
        CancellationToken token)
    {
        using (pedido)
        {
            pedido.Headers.TryAddWithoutValidation("Authorization", autorizacion);
            using HttpResponseMessage respuesta = await _clientes.CreateClient(NombreDelCliente).SendAsync(pedido, token);
            byte[] cuerpo = await respuesta.Content.ReadAsByteArrayAsync(token);
            return new RespuestaDePagos((int)respuesta.StatusCode,
                respuesta.Content.Headers.ContentType?.ToString(),
                respuesta.Headers.Location?.OriginalString, cuerpo);
        }
    }
}
