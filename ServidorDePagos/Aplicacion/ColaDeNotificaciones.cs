using System.Threading.Channels;

namespace ServidorDePagos.Aplicacion;

// Avisos pedidos a mano (POST /api/pagos/{id}/notificaciones) que el notificador tiene que mandar ya,
// aunque la notificación automática esté apagada (PAGOS_NOTIFICAR=false). Despierta al notificador
// sin esperar a su próxima revisión de la base.
public sealed class ColaDeNotificaciones
{
    private readonly Channel<Guid> _canal = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EncolarAsync(Guid idPago, CancellationToken token = default)
    {
        return _canal.Writer.WriteAsync(idPago, token);
    }

    // Espera como mucho el tiempo dado y devuelve todo lo que haya llegado (o nada).
    public async Task<IReadOnlyList<Guid>> TomarAsync(TimeSpan espera, CancellationToken token)
    {
        using CancellationTokenSource limite = CancellationTokenSource.CreateLinkedTokenSource(token);
        limite.CancelAfter(espera);
        try
        {
            await _canal.Reader.WaitToReadAsync(limite.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Array.Empty<Guid>();
        }

        List<Guid> pedidos = new();
        while (_canal.Reader.TryRead(out Guid idPago))
        {
            pedidos.Add(idPago);
        }

        return pedidos;
    }
}
