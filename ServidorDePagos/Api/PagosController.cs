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

    public PagosController(ServicioDePagos pagos)
    {
        _pagos = pagos;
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
}
