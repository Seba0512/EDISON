using Microsoft.Extensions.Logging;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Aplicacion;

// SGP4: avisa al servidor principal de cada pago acreditado. Entrega lo vencido, aplica el
// resultado (enviada, reintento con espera exponencial o descartada) y atiende el reenvío manual.
// La notificación es at-least-once: SP absorbe los repetidos con UNIQUE(id_pago) (SP3).
public sealed class ServicioDeNotificaciones
{
    private readonly IRepositorioDePagos _pagos;
    private readonly IRepositorioDeNotificaciones _notificaciones;
    private readonly IWebhookDelPrincipal _webhook;
    private readonly ColaDeNotificaciones _cola;
    private readonly PoliticaDeReintentos _reintentos;
    private readonly ILogger<ServicioDeNotificaciones> _registro;

    public ServicioDeNotificaciones(IRepositorioDePagos pagos, IRepositorioDeNotificaciones notificaciones,
        IWebhookDelPrincipal webhook, ColaDeNotificaciones cola, PoliticaDeReintentos reintentos,
        ILogger<ServicioDeNotificaciones> registro)
    {
        _pagos = pagos;
        _notificaciones = notificaciones;
        _webhook = webhook;
        _cola = cola;
        _reintentos = reintentos;
        _registro = registro;
    }

    public async Task EntregarVencidasAsync(CancellationToken token)
    {
        foreach (NotificacionPendiente notificacion in await _notificaciones.ListarVencidasAsync(DateTime.UtcNow, token))
        {
            await EntregarAsync(notificacion, token);
        }
    }

    // Reenvío pedido a mano: si ya se envió entre que se pidió y ahora, no hay nada que hacer.
    public async Task EntregarAsync(Guid idPago, CancellationToken token)
    {
        NotificacionPendiente? notificacion = await _notificaciones.BuscarPendienteAsync(idPago, token);
        if (notificacion is not null)
        {
            await EntregarAsync(notificacion, token);
        }
    }

    // POST /api/pagos/{id}/notificaciones (§8.2): sirve con PAGOS_NOTIFICAR=false y para la demo de
    // SP3 (dispararlo dos veces → nueva:false del lado de SP). El pago llega ya validado contra el
    // usuario del token.
    public async Task ReenviarAsync(Pago pago, CancellationToken token)
    {
        pago.ExigirQueSePuedaNotificar();
        await _notificaciones.ProgramarAhoraAsync(pago.Id, DateTime.UtcNow, token);
        await _cola.EncolarAsync(pago.Id, token);
    }

    private async Task EntregarAsync(NotificacionPendiente notificacion, CancellationToken token)
    {
        Pago? pago = await _pagos.BuscarAsync(notificacion.IdPago, token);
        if (pago is null || !pago.EstaAcreditado)
        {
            await _notificaciones.DescartarAsync(notificacion.IdPago, "El pago no existe o no está acreditado", token);
            return;
        }

        ResultadoDeEntrega resultado = await _webhook.EnviarAsync(AvisoDePagoAcreditado.De(pago), token);
        await AplicarAsync(notificacion, resultado, token);
    }

    private async Task AplicarAsync(NotificacionPendiente notificacion, ResultadoDeEntrega resultado,
        CancellationToken token)
    {
        if (resultado.Entregada)
        {
            await _notificaciones.MarcarEnviadaAsync(notificacion.IdPago, DateTime.UtcNow, token);
            _registro.LogInformation("Pago {IdPago} notificado al servidor principal", notificacion.IdPago);
        }
        else if (resultado.Reintentable)
        {
            await ReprogramarAsync(notificacion.ConOtroIntento(), resultado.Detalle, token);
        }
        else
        {
            await _notificaciones.DescartarAsync(notificacion.IdPago, resultado.Detalle, token);
            _registro.LogError("El servidor principal rechazó el aviso del pago {IdPago} y no se reintenta: {Detalle}",
                notificacion.IdPago, resultado.Detalle);
        }
    }

    private async Task ReprogramarAsync(NotificacionPendiente notificacion, string detalle, CancellationToken token)
    {
        TimeSpan espera = _reintentos.EsperaTras(notificacion.Intentos);
        await _notificaciones.ReprogramarAsync(notificacion, DateTime.UtcNow.Add(espera), detalle, token);
        _registro.LogWarning("Aviso del pago {IdPago} sin entregar (intento {Intento}): {Detalle}. Se reintenta en {Espera} s",
            notificacion.IdPago, notificacion.Intentos, detalle, espera.TotalSeconds);
    }
}
