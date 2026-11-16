using System.Runtime.InteropServices;

namespace ClienteAdministrativo.Tests;

// Pruebas del cliente administrativo sin red: los stubs gRPC se crean sobre un CallInvoker falso.
internal static class Ejecucion
{
    public static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"Pruebas del cliente administrativo | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
        IEnumerable<Prueba> casos = LlamadasRemotasTests.Casos()
            .Concat(ConsultasTests.Casos())
            .Concat(SeguimientoTests.Casos());

        int aprobadas = 0;
        int fallidas = 0;
        foreach (Prueba prueba in casos)
        {
            try
            {
                await prueba.Ejecutar().WaitAsync(TimeSpan.FromSeconds(30));
                Console.WriteLine($"PASS | {prueba.Nombre}");
                aprobadas++;
            }
            catch (Exception error)
            {
                Console.WriteLine($"FAIL | {prueba.Nombre} | {error}");
                fallidas++;
            }
        }

        Console.WriteLine($"RESULTADO | PASS={aprobadas} FAIL={fallidas}");
        return fallidas == 0 ? 0 : 1;
    }
}
