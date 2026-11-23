using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;

namespace ServidorDePagos.Api;

// Recurso "pagos" (§8.2): registrar (SGP1) y consultar (SGP3, CWP4). Solo traduce HTTP al caso de
// uso; los errores los convierte FiltroDeExcepciones en ProblemDetails.
[ApiController]
[Authorize]
[Route("api/pagos")]
public sealed class PagosController : ControllerBase
{
    private readonly ServicioDePagos _pagos;
    private readonly ServicioDeNotificaciones _notificaciones;

    public PagosController(ServicioDePagos pagos, ServicioDeNotificaciones notificaciones)
    {
        _pagos = pagos;
        _notificaciones = notificaciones;
    }

    // 202 y no 201: el pago queda registrado pero su resultado se conoce después (SGP2). Location
    // es relativa para que el servidor web la pueda reenviar tal cual al navegador.
    [HttpPost]
    public async Task<IActionResult> RegistrarAsync(PedidoDePagoHttp pedido, CancellationToken token)
    {
        Pago pago = await _pagos.RegistrarAsync(User.Usuario(), pedido.APedido(), token);
        return Accepted($"/api/pagos/{pago.Id}", PagoRegistradoHttp.De(pago));
    }

    [HttpGet("{id:guid}")]
    public async Task<PagoHttp> ConsultarAsync(Guid id, CancellationToken token)
    {
        return PagoHttp.De(await _pagos.ConsultarAsync(id, User.Usuario(), token));
    }

    [HttpGet]
    public async Task<IReadOnlyList<PagoHttp>> ListarAsync(CancellationToken token)
    {
        return PagoHttp.De(await _pagos.ListarDeUsuarioAsync(User.Usuario(), token));
    }

    // Subrecurso "notificaciones" del pago: crear una es pedir que se reenvíe el aviso al servidor
    // principal (SGP4 con PAGOS_NOTIFICAR=false, demo de SP3). 202: se manda en segundo plano.
    [HttpPost("{id:guid}/notificaciones")]
    public async Task<IActionResult> ReenviarNotificacionAsync(Guid id, CancellationToken token)
    {
        Pago pago = await _pagos.ConsultarAsync(id, User.Usuario(), token);
        await _notificaciones.ReenviarAsync(pago, token);
        return Accepted($"/api/pagos/{pago.Id}", PagoHttp.De(pago));
    }
}
