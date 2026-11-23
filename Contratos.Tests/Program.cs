using System.Runtime.InteropServices;
using Contratos.Tests;

// Sin argumentos corre las pruebas de la firma del webhook y del formato de los eventos. Con
// --rabbit corre además las de la topología contra un RabbitMQ real (el del compose), leyendo la
// conexión de RABBITMQ_HOST, RABBITMQ_USUARIO y RABBITMQ_CLAVE.
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine(
    $"Pruebas de los contratos | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
IEnumerable<Prueba> casos = FirmaDeWebhookTests.Casos().Concat(FormatoDeEventoTests.Casos())
    .Concat(PoliticaDeUrlDeWebhookTests.Casos());
if (args.Contains("--rabbit"))
{
    casos = casos.Concat(TopologiaRabbitTests.Casos());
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
