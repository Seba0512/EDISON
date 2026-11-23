using System.Runtime.InteropServices;

namespace ServidorDePagos.Tests;

// Sin argumentos corre las pruebas de dominio, del caso de uso, del cliente gRPC y de la API (en
// proceso, con dobles). Con --mysql "<cadena>" corre además las del repositorio contra una base
// pagos creada con db/02-pagos.sql (borra los pagos de prueba al final).
// No usa instrucciones de nivel superior: el Program de ServidorDePagos es el que levanta la API.
internal static class Ejecucion
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"Pruebas del servidor de pagos | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
        IEnumerable<Prueba> casos = TarjetaTests.Casos().Concat(PagoTests.Casos())
            .Concat(ServicioDePagosTests.Casos()).Concat(ReservasRemotasTests.Casos())
            .Concat(NotificacionesTests.Casos()).Concat(WebhookDelPrincipalTests.Casos())
            .Concat(ApiDePagosTests.Casos());
        if (args.Length == 2 && args[0] == "--mysql")
        {
            casos = casos.Concat(RepositorioDePagosMysqlTests.Casos(args[1]));
        }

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
