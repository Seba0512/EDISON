using ClienteAdministrativo.Remoto;
using ClienteAdministrativo.Vistas;
using Contratos.Estadisticas;
using Grpc.Core;

namespace ClienteAdministrativo.Opciones;

// CA1: elegir un modelo y ver sus estadísticas a medida que cambian (gRPC server streaming). El
// corte lo da el administrador con Enter: una tarea espera la tecla y cancela el token, sin Thread.
// Console.ReadLine no tiene versión async, por eso esa espera corre en Task.Run.
internal sealed class SeguimientoDeModelo
{
    private const string Servicio = "el servidor de estadísticas";

    private readonly EstadisticasRemotas _estadisticas;
    private readonly Func<Task> _esperarCorte;

    public SeguimientoDeModelo(EstadisticasRemotas estadisticas)
        : this(estadisticas, () => Task.Run(Console.ReadLine))
    {
    }

    // La espera del corte se inyecta para probar el seguimiento sin teclado.
    public SeguimientoDeModelo(EstadisticasRemotas estadisticas, Func<Task> esperarCorte)
    {
        _estadisticas = estadisticas;
        _esperarCorte = esperarCorte;
    }

    public async Task EjecutarAsync()
    {
        IReadOnlyList<string> modelos = await _estadisticas.ListarModelosAsync();
        if (modelos.Count == 0)
        {
            Consola.Info("Todavía no hay estadísticas de ningún modelo.");
            return;
        }

        Presentadores.MostrarNombres(modelos);
        if (SeleccionDeModelo.Elegir(modelos.Count) is int indice)
            await SeguirHastaElCorteAsync(modelos[indice]);
    }

    // Siempre se espera el Enter antes de volver: si el stream terminara antes y la tarea quedara
    // leyendo la consola, se tragaría la próxima opción del menú.
    public async Task SeguirHastaElCorteAsync(string modelo)
    {
        Consola.Info($"Siguiendo {modelo} en vivo. Presione Enter para volver al menú.");
        using CancellationTokenSource corte = new();
        Task esperaDelCorte = CancelarAlCortarAsync(corte);
        string? desenlace = await MostrarCambiosAsync(modelo, corte.Token);
        if (desenlace is not null)
            Consola.Error($"{desenlace} Presione Enter para volver al menú.");

        await esperaDelCorte;
    }

    private async Task CancelarAlCortarAsync(CancellationTokenSource corte)
    {
        await _esperarCorte();
        corte.Cancel();
    }

    // Devuelve null si cortó el administrador, o el motivo por el que terminó el seguimiento.
    private async Task<string?> MostrarCambiosAsync(string modelo, CancellationToken corte)
    {
        try
        {
            await foreach (EstadisticaDeModelo cifra in _estadisticas.SeguirAsync(modelo, corte))
                Presentadores.MostrarCifra(cifra);

            return "El servidor de estadísticas cerró el seguimiento.";
        }
        catch (Exception error) when (CortoElAdministrador(error, corte))
        {
            return null;
        }
        catch (RpcException error)
        {
            return ErroresRemotos.Describir(error, Servicio);
        }
    }

    // Según en qué punto llega la cancelación, gRPC la informa como Cancelled o como
    // OperationCanceledException. Las dos son el corte pedido y no un error.
    private static bool CortoElAdministrador(Exception error, CancellationToken corte)
        => corte.IsCancellationRequested
           && error is RpcException { StatusCode: StatusCode.Cancelled } or OperationCanceledException;
}
