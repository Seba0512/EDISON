using ClienteAdministrativo.Opciones;
using ClienteAdministrativo.Remoto;
using Contratos.Estadisticas;
using Grpc.Core;
using static ClienteAdministrativo.Tests.Verificaciones;

namespace ClienteAdministrativo.Tests;

// CA1: el seguimiento muestra cada cifra, se corta con el "Enter" (inyectado) cancelando la
// llamada, y si el stream termina o falla no cae y espera igual el Enter antes de volver al menú.
internal static class SeguimientoTests
{
    private static readonly TimeSpan Margen = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Pausa = TimeSpan.FromMilliseconds(300);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("S01 muestra las cifras en vivo y el Enter cancela la llamada", CortaConEnter);
        yield return new("S02 si el servidor cierra el stream, espera el Enter antes de volver", ServidorCierra);
        yield return new("S03 si el stream falla con Unavailable, informa y no cae", StreamFalla);
    }

    private static async Task CortaConEnter()
    {
        InvocadorFalso invocador = new() { Cambios = new object[] { Cifra(1), Cifra(3) } };
        TaskCompletionSource enter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StringWriter salida = new();
        await ConSalidaCapturada(salida, async () =>
        {
            Task seguimiento = Iniciar(invocador, enter);
            await invocador.EsperandoCambios.WaitAsync(Margen);
            enter.SetResult();
            await seguimiento.WaitAsync(Margen);
        });
        Exigir(invocador.Llamadas.Single().Token.IsCancellationRequested, "El Enter cancela la llamada");
        Exigir(salida.ToString().Contains("confirmadas 3"), "Muestra la última cifra recibida");
        Exigir(invocador.Llamadas.Single().Vencimiento is null, "El seguimiento no lleva deadline");
    }

    private static async Task ServidorCierra()
    {
        InvocadorFalso invocador = new() { Cambios = new object[] { Cifra(1) }, TerminaSolo = true };
        await ExigirQueEspereElEnter(invocador, "cerró el seguimiento");
    }

    private static async Task StreamFalla()
    {
        InvocadorFalso invocador = new()
        {
            FallaAlTerminar = new RpcException(new Status(StatusCode.Unavailable, "sin conexión"))
        };
        await ExigirQueEspereElEnter(invocador, "No se pudo conectar");
    }

    private static async Task ExigirQueEspereElEnter(InvocadorFalso invocador, string aviso)
    {
        TaskCompletionSource enter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StringWriter salida = new();
        bool terminoAntes = false;
        await ConSalidaCapturada(salida, async () =>
        {
            Task seguimiento = Iniciar(invocador, enter);
            await Task.Delay(Pausa);
            terminoAntes = seguimiento.IsCompleted;
            enter.SetResult();
            await seguimiento.WaitAsync(Margen);
        });
        Exigir(!terminoAntes, "No vuelve al menú hasta el Enter: si no, la tarea se tragaría la próxima opción");
        Exigir(salida.ToString().Contains(aviso), $"Informa '{aviso}'");
    }

    private static Task Iniciar(InvocadorFalso invocador, TaskCompletionSource enter)
    {
        EstadisticasRemotas remotas = new(new Estadisticas.EstadisticasClient(invocador));
        return new SeguimientoDeModelo(remotas, () => enter.Task).SeguirHastaElCorteAsync("Model Y");
    }

    // Lo que el seguimiento imprime queda en la prueba; la consola se restaura aunque falle.
    private static async Task ConSalidaCapturada(StringWriter salida, Func<Task> accion)
    {
        TextWriter original = Console.Out;
        Console.SetOut(salida);
        try
        {
            await accion();
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static EstadisticaDeModelo Cifra(int confirmadas)
        => new() { Modelo = "Model Y", ReservasConfirmadas = confirmadas, VentasAcreditadas = 1, TotalFacturado = 52000 };
}
