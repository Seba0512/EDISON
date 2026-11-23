using Microsoft.Net.Http.Headers;
using ServidorWebDeVentas.Infraestructura;

namespace ServidorWebDeVentas.Api;

// CWP4 (§8.1): pagar una reserva confirmada y ver los pagos. Este servidor valida el token y
// reenvía al de pagos con el mismo Bearer; el que decide es el servidor de pagos (§8.2).
internal static class PagosEndpoints
{
    // Un pedido de pago son unas decenas de bytes: con esto alcanza y no se reenvía cualquier cosa.
    private const long BytesMaximosDelPedido = 16 * 1024;

    public static void Mapear(RouteGroupBuilder api)
    {
        RouteGroupBuilder pagos = api.MapGroup("/pagos").RequireAuthorization();
        pagos.MapPost(string.Empty, PagarAsync);
        pagos.MapGet(string.Empty, (HttpContext contexto, PagosRemotos remotos, CancellationToken token)
            => ReenviarAsync(remotos.ConsultarAsync("/api/pagos", Autorizacion(contexto), token)));
        pagos.MapGet("/{id:guid}", (Guid id, HttpContext contexto, PagosRemotos remotos, CancellationToken token)
            => ReenviarAsync(remotos.ConsultarAsync($"/api/pagos/{id}", Autorizacion(contexto), token)));
    }

    // El cuerpo se reenvía tal cual: lo valida el servidor de pagos y su 400 vuelve al navegador.
    private static async Task<IResult> PagarAsync(HttpContext contexto, PagosRemotos remotos, CancellationToken token)
    {
        byte[] cuerpo = await LeerCuerpoAcotadoAsync(contexto.Request, token);
        return await ReenviarAsync(remotos.PublicarAsync("/api/pagos", Autorizacion(contexto), cuerpo, token));
    }

    // Se corta acá y no con el límite de Kestrel, así vale igual detrás de cualquier servidor.
    private static async Task<byte[]> LeerCuerpoAcotadoAsync(HttpRequest pedido, CancellationToken token)
    {
        using MemoryStream cuerpo = new();
        byte[] buffer = new byte[4096];
        int leidos;
        while ((leidos = await pedido.Body.ReadAsync(buffer, token)) > 0)
        {
            cuerpo.Write(buffer, 0, leidos);
            if (cuerpo.Length > BytesMaximosDelPedido)
            {
                throw new BadHttpRequestException("El pedido de pago es demasiado grande",
                    StatusCodes.Status413PayloadTooLarge);
            }
        }

        return cuerpo.ToArray();
    }

    private static string Autorizacion(HttpContext contexto)
    {
        return contexto.Request.Headers[HeaderNames.Authorization].ToString();
    }

    private static async Task<IResult> ReenviarAsync(Task<RespuestaDePagos> pedido)
    {
        return new RespuestaReenviada(await pedido);
    }

    // Devuelve al navegador el código, el tipo, la Location relativa (§8.2) y el cuerpo de pagos.
    private sealed class RespuestaReenviada : IResult
    {
        private readonly RespuestaDePagos _respuesta;

        public RespuestaReenviada(RespuestaDePagos respuesta)
        {
            _respuesta = respuesta;
        }

        public async Task ExecuteAsync(HttpContext contexto)
        {
            contexto.Response.StatusCode = _respuesta.Estado;
            if (_respuesta.TipoDeContenido is not null)
            {
                contexto.Response.ContentType = _respuesta.TipoDeContenido;
            }

            if (_respuesta.Ubicacion is not null)
            {
                contexto.Response.Headers.Location = _respuesta.Ubicacion;
            }

            await contexto.Response.Body.WriteAsync(_respuesta.Cuerpo);
        }
    }
}
