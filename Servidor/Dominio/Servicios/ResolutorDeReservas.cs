using System.Collections.Concurrent;

namespace Servidor.Dominio.Servicios;

// Fabricación pura: lleva la cuenta de las esperas de las reservas pendientes. Cada reserva tiene
// su propio CancellationTokenSource, vinculado al token de apagado del servidor, así una espera
// se corta por dos causas distintas: el usuario cancela la reserva o el servidor se apaga.
public sealed class ResolutorDeReservas
{
    private const int IntentosDeResolucion = 5;
    private static readonly TimeSpan PausaEntreIntentos = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _pendientes = new();
    // Esperas lanzadas que todavía no terminaron. Se usa como conjunto: el valor no importa.
    private readonly ConcurrentDictionary<Task, byte> _enCurso = new();
    private readonly Func<Guid, Task> _resolver;
    private readonly CancellationToken _apagado;

    public ResolutorDeReservas(Func<Guid, Task> resolver, CancellationToken apagado)
    {
        _resolver = resolver;
        _apagado = apagado;
    }

    // Lanza la espera y devuelve enseguida. La demora es cero para una reserva que ya venció
    // (por ejemplo tras un reinicio del servidor).
    public void Programar(Guid idReserva, TimeSpan demora)
    {
        CancellationTokenSource cancelacion = CancellationTokenSource.CreateLinkedTokenSource(_apagado);
        // Se captura antes de publicarlo: Cancelar puede disponer el CTS cuando ya está registrado.
        CancellationToken token = cancelacion.Token;
        _pendientes[idReserva] = cancelacion;
        // Una misma espera y CTS abarcan todos los reintentos, sin ventanas de registro entre ellos.
        Seguir(ResolverTrasDemoraAsync(new EsperaDeReserva(idReserva, cancelacion), demora, token));
    }

    // Al apagar, las esperas se cortan solas con el token de apagado. Las que ya estaban resolviendo
    // no lo miran: terminan de escribir en la base y de generar el comprobante, y eso se espera acá.
    public Task EsperarResolucionesEnCursoAsync()
    {
        return Task.WhenAll(_enCurso.Keys);
    }

    // Cancelación del usuario: corta la espera si la reserva todavía estaba esperando.
    public void Cancelar(Guid idReserva)
    {
        if (_pendientes.TryRemove(idReserva, out CancellationTokenSource? cancelacion))
        {
            cancelacion.Cancel();
            cancelacion.Dispose();
        }
    }

    // Se registra antes de esperarla: si la espera ya terminó, el await sigue de largo y el finally
    // la saca enseguida, así que ninguna espera terminada queda en el conjunto.
    private void Seguir(Task espera)
    {
        _enCurso.TryAdd(espera, 0);
        _ = QuitarAlTerminarAsync(espera);
    }

    // ResolverTrasDemoraAsync atrapa sus propias excepciones, así que este await no espera errores:
    // solo marca el punto en que la espera terminó.
    private async Task QuitarAlTerminarAsync(Task espera)
    {
        try
        {
            await espera;
        }
        finally
        {
            _enCurso.TryRemove(espera, out _);
        }
    }

    private async Task ResolverTrasDemoraAsync(
        EsperaDeReserva espera, TimeSpan demora, CancellationToken token)
    {
        try
        {
            for (int intento = 1; intento <= IntentosDeResolucion; intento++)
            {
                try
                {
                    await Task.Delay(demora, token);
                    await _resolver(espera.IdReserva);
                    return;
                }
                catch (Exception excepcion) when (excepcion is not OperationCanceledException)
                {
                    // El CTS sigue registrado durante el fallo y la pausa, así Cancelar corta toda
                    // la cadena aunque llegue mientras se informa el error del intento anterior.
                    bool reintentar = intento < IntentosDeResolucion && !token.IsCancellationRequested;
                    InformarFalla(espera.IdReserva, intento, excepcion, reintentar);
                    if (!reintentar)
                    {
                        return;
                    }

                    demora = PausaEntreIntentos;
                }
            }
        }
        catch (OperationCanceledException) when (_apagado.IsCancellationRequested)
        {
            // Apagado del servidor: la reserva no se toca. Queda Pendiente en la base y el próximo
            // arranque la reprograma con la demora que le quede.
            Console.WriteLine($"Servidor en cierre: la reserva {espera.IdReserva} queda pendiente.");
        }
        catch (OperationCanceledException)
        {
            // Cancelación del usuario: es el final esperado. El estado Cancelada lo persiste
            // ServicioDeReservas.
            Console.WriteLine($"La espera de la reserva {espera.IdReserva} fue cancelada.");
        }
        finally
        {
            // Por cualquier camino el CTS sale del diccionario, para que las reservas resueltas
            // normalmente no queden en memoria. Solo se saca el propio: si Cancelar ya lo sacó y lo
            // dispuso, no hay nada que hacer.
            if (_pendientes.TryRemove(KeyValuePair.Create(espera.IdReserva, espera.Cancelacion)))
            {
                espera.Cancelacion.Dispose();
            }
        }
    }

    private static void InformarFalla(Guid idReserva, int intento, Exception excepcion, bool reintentar)
    {
        string desenlace = reintentar
            ? $"se reintenta en {PausaEntreIntentos.TotalSeconds:0} s"
            : "queda pendiente hasta el próximo arranque del servidor";
        Console.Error.WriteLine(
            $"No se pudo resolver la reserva {idReserva} " +
            $"(intento {intento} de {IntentosDeResolucion}), {desenlace}: {excepcion.Message}");
    }

    private readonly record struct EsperaDeReserva(
        Guid IdReserva, CancellationTokenSource Cancelacion);
}
