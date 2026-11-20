using System.Runtime.InteropServices;

namespace ServidorWebDeVentas.Tests;

// Sin argumentos corre las pruebas del cliente gRPC, de la traducción de eventos y de la API con
// el WebSocket (en proceso, con el principal y pagos simulados). Con --rabbit corre además el
// catálogo en vivo de punta a punta contra un RabbitMQ real, leyendo la conexión de RABBITMQ_*.
// No usa instrucciones de nivel superior: el Program del servidor web es el que levanta la API.
internal static class Ejecucion
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"Pruebas del servidor web | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
        IEnumerable<Prueba> casos = PrincipalRemotoTests.Casos().Concat(CambiosDelCatalogoTests.Casos())
            .Concat(ApiWebTests.Casos()).Concat(CatalogoEnVivoTests.Casos()).Concat(ClienteWebTests.Casos());
        if (args.Contains("--rabbit"))
        {
            casos = casos.Concat(CatalogoEnVivoTests.CasosConRabbit());
        }

        int aprobadas = 0;
        int fallidas = 0;
        foreach (Prueba prueba in casos)
        {
            try
            {
                await prueba.Ejecutar().WaitAsync(TimeSpan.FromSeconds(60));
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
