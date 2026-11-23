using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServidorDePagos.Aplicacion;

namespace ServidorDePagos.Infraestructura;

// SGP4 en segundo plano: cada segundo entrega los avisos vencidos (solo si PAGOS_NOTIFICAR=true) y
// atiende enseguida los reenvíos pedidos a mano (siempre). Un solo bucle: los avisos salen de a uno
// y nunca se manda el mismo dos veces a la vez. Todo con Task y Channel, sin Thread.
public sealed class NotificadorDePagos : BackgroundService
{
    private static readonly TimeSpan IntervaloDeRevision = TimeSpan.FromSeconds(1);

    private readonly ServicioDeNotificaciones _notificaciones;
    private readonly ColaDeNotificaciones _cola;
    private readonly bool _automatico;
    private readonly ILogger<NotificadorDePagos> _registro;

    public NotificadorDePagos(ServicioDeNotificaciones notificaciones, ColaDeNotificaciones cola,
        bool automatico, ILogger<NotificadorDePagos> registro)
    {
        _notificaciones = notificaciones;
        _cola = cola;
        _automatico = automatico;
        _registro = registro;
    }

    protected override async Task ExecuteAsync(CancellationToken detener)
    {
        _registro.LogInformation("Notificación automática de pagos acreditados: {Estado}",
            _automatico ? "activada" : "desactivada (PAGOS_NOTIFICAR=false)");
        while (!detener.IsCancellationRequested)
        {
            if (_automatico)
            {
                await IntentarAsync(_notificaciones.EntregarVencidasAsync, detener);
            }

            foreach (Guid idPago in await _cola.TomarAsync(IntervaloDeRevision, detener))
            {
                await IntentarAsync(token => _notificaciones.EntregarAsync(idPago, token), detener);
            }
        }
    }

    // Borde del servicio: una base caída no puede terminar el bucle. El aviso sigue pendiente en la
    // base y se vuelve a intentar en la próxima vuelta.
    private async Task IntentarAsync(Func<CancellationToken, Task> accion, CancellationToken detener)
    {
        try
        {
            await accion(detener);
        }
        catch (Exception error) when (!detener.IsCancellationRequested)
        {
            _registro.LogError(error, "Falló la entrega de avisos de pago; se reintenta");
        }
    }
}
