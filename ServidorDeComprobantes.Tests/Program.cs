using System.Runtime.InteropServices;

namespace ServidorDeComprobantes.Tests;

// Pruebas del comprobante de venta y de su generación sobre un directorio temporal real.
internal static class Ejecucion
{
    public static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"Pruebas del servidor de comprobantes | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
        IEnumerable<Prueba> casos = ComprobanteDeVentaTests.Casos().Concat(GeneracionDeComprobantesTests.Casos());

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
