using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Excepciones;

namespace ServidorDePagos.Infraestructura;

// SGP2: consume la cola de pagos en segundo plano. Al arrancar vuelve a encolar los que quedaron
// Pendiente (mismo criterio que ReprogramarPendientesAsync en SP). Cada pago se procesa en su
// propia Task, sin frenar la lectura, y se guarda para esperarla al apagar, igual que
// ResolutorDeReservas. Todo con Task y Channel: nada de Thread.
public sealed class ProcesadorDePagos : BackgroundService
{
    private readonly ColaDePagos _cola;
    private readonly ServicioDePagos _pagos;
    private readonly TimeSpan _demora;
    private readonly ILogger<ProcesadorDePagos> _registro;
    private readonly ConcurrentDictionary<Task, byte> _enCurso = new();

    public ProcesadorDePagos(ColaDePagos cola, ServicioDePagos pagos, TimeSpan demora,
        ILogger<ProcesadorDePagos> registro)
    {
        _cola = cola;
        _pagos = pagos;
        _demora = demora;
        _registro = registro;
    }

    protected override async Task ExecuteAsync(CancellationToken detener)
    {
        await ReencolarPendientesAsync(detener);
        await foreach (Guid idPago in _cola.LeerAsync(detener))
        {
            Seguir(ProcesarTrasDemoraAsync(idPago, detener));
        }
    }

    public override async Task StopAsync(CancellationToken token)
    {
        await base.StopAsync(token);
        await Task.WhenAll(_enCurso.Keys).WaitAsync(token);
    }

    private async Task ReencolarPendientesAsync(CancellationToken detener)
    {
        IReadOnlyList<Guid> pendientes = await _pagos.ListarPendientesAsync(detener);
        foreach (Guid idPago in pendientes)
        {
            await _cola.EncolarAsync(idPago, detener);
        }

        _registro.LogInformation("Pagos pendientes reencolados al arrancar: {Cantidad}", pendientes.Count);
    }

    private void Seguir(Task tarea)
    {
        _enCurso.TryAdd(tarea, 0);
        _ = tarea.ContinueWith(terminada => _enCurso.TryRemove(terminada, out _), TaskScheduler.Default);
    }

    // Borde del procesamiento: ningún pago puede tirar abajo al servicio. Una regla incumplida no
    // se reintenta; una falla técnica (base o SP caídos) vuelve a la cola y se reintenta tras la
    // demora. Si se está apagando, el pago queda Pendiente y se retoma al arrancar.
    private async Task ProcesarTrasDemoraAsync(Guid idPago, CancellationToken detener)
    {
        try
        {
            await Task.Delay(_demora, detener);
            await _pagos.ProcesarAsync(idPago, detener);
        }
        catch (OperationCanceledException) when (detener.IsCancellationRequested)
        {
            _registro.LogInformation("Pago {IdPago} sin procesar por el cierre; se retoma al arrancar", idPago);
        }
        catch (DominioException error)
        {
            _registro.LogWarning("Pago {IdPago} descartado: {Motivo}", idPago, error.Message);
        }
        catch (PrincipalNoDisponibleException error)
        {
            _registro.LogWarning("Pago {IdPago}: {Motivo}; se reintenta", idPago, error.Message);
            await _cola.EncolarAsync(idPago, CancellationToken.None);
        }
        catch (Exception error)
        {
            _registro.LogError(error, "Falló el procesamiento del pago {IdPago}; se reintenta", idPago);
            await _cola.EncolarAsync(idPago, CancellationToken.None);
        }
    }
}
