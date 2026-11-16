using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ServidorDePagos.Aplicacion;

namespace ServidorDePagos.Api;

// Subrecurso "pagos de una reserva" (SGP3): todos los intentos, rechazados incluidos; como mucho
// uno Acreditado.
[ApiController]
[Authorize]
[Route("api/reservas/{idReserva:guid}/pagos")]
public sealed class ReservasPagosController : ControllerBase
{
    private readonly ServicioDePagos _pagos;

    public ReservasPagosController(ServicioDePagos pagos)
    {
        _pagos = pagos;
    }

    [HttpGet]
    public async Task<IReadOnlyList<PagoHttp>> ListarAsync(Guid idReserva, CancellationToken token)
    {
        return PagoHttp.De(await _pagos.ListarDeReservaAsync(idReserva, User.Usuario(), token));
    }
}
