using System.Threading.Channels;

namespace ServidorDePagos.Aplicacion;

// Pagos registrados que esperan ser procesados (SGP2). El Channel desacopla la respuesta HTTP
// (202 apenas se registra) del procesamiento, que demora: es el productor/consumidor async de
// .NET, sin Thread ni polling. Vive en memoria: lo que quede al apagar sigue Pendiente en la base y
// se vuelve a encolar al arrancar.
public sealed class ColaDePagos
{
    private readonly Channel<Guid> _canal = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EncolarAsync(Guid idPago, CancellationToken token = default)
    {
        return _canal.Writer.WriteAsync(idPago, token);
    }

    public IAsyncEnumerable<Guid> LeerAsync(CancellationToken token)
    {
        return _canal.Reader.ReadAllAsync(token);
    }
}
