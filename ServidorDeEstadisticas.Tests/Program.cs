using System.Runtime.InteropServices;

namespace ServidorDeEstadisticas.Tests;

// Sin argumentos corre las pruebas del dominio, de la proyección (con un almacén en memoria) y del
// servicio gRPC (sin red, con un contexto de llamada de prueba).
// Con --mysql "<cadena>" corre además las del almacén contra una base creada con
// db/03-estadisticas.sql: el almacén y las consultas (borra los datos de prueba al final).
internal static class Ejecucion
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"Pruebas del servidor de estadísticas | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
        IEnumerable<Prueba> casos = EstadisticaDeModeloTests.Casos().Concat(ProyeccionDeEventosTests.Casos())
            .Concat(SeguimientoEnVivoTests.Casos());
        if (args.Length == 2 && args[0] == "--mysql")
        {
            casos = casos.Concat(AlmacenMysqlTests.Casos(args[1])).Concat(ConsultasMysqlTests.Casos(args[1]));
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
