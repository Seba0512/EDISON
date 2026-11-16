using Contratos.Eventos;
using ServidorDeComprobantes.Aplicacion;
using ServidorDeComprobantes.Infraestructura;
using static ServidorDeComprobantes.Tests.Verificaciones;

namespace ServidorDeComprobantes.Tests;

// Generación sobre un directorio temporal real: idempotencia ante reentregas y competencia entre
// instancias que comparten el volumen (SC2).
internal static class GeneracionDeComprobantesTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("G01 una venta genera su comprobante y no deja temporales", () => EnDirectorio(Genera));
        yield return new("G02 la reentrega no regenera ni modifica el comprobante", () => EnDirectorio(Reentrega));
        yield return new("G03 dos instancias con la misma venta publican un solo comprobante",
            () => EnDirectorio(DosInstancias));
        yield return new("G04 seis ventas entre tres instancias dan seis comprobantes", () => EnDirectorio(SeisVentas));
    }

    private static GeneracionDeComprobantes Instancia(string directorio, string nombre, TimeSpan? demora = null)
        => new(new ComprobantesDeVentaEnDisco(directorio), new OpcionesDeGeneracion(demora ?? TimeSpan.Zero, nombre),
            new SinNotificacion());

    private static async Task Genera(string directorio)
    {
        VentaRegistrada venta = ComprobanteDeVentaTests.Venta();
        ResultadoDeGeneracion resultado = await Instancia(directorio, "instancia-1").GenerarAsync(venta, default);
        string ruta = Path.Combine(directorio, resultado.Archivo);
        Exigir(resultado.Nuevo && File.Exists(ruta), "Debe crear el comprobante");
        Exigir((await File.ReadAllTextAsync(ruta)).Contains("Generado por: instancia-1"), "Dice quién lo generó");
        Exigir(Directory.GetFiles(directorio).Length == 1, "No deja temporales");
    }

    private static async Task Reentrega(string directorio)
    {
        VentaRegistrada venta = ComprobanteDeVentaTests.Venta();
        ResultadoDeGeneracion primero = await Instancia(directorio, "instancia-1").GenerarAsync(venta, default);
        string ruta = Path.Combine(directorio, primero.Archivo);
        string original = await File.ReadAllTextAsync(ruta);
        ResultadoDeGeneracion segundo = await Instancia(directorio, "instancia-2").GenerarAsync(venta, default);
        Exigir(!segundo.Nuevo && segundo.Archivo == primero.Archivo, "La reentrega no genera otro");
        Exigir(await File.ReadAllTextAsync(ruta) == original, "El comprobante existente no se modifica");
    }

    private static async Task DosInstancias(string directorio)
    {
        VentaRegistrada venta = ComprobanteDeVentaTests.Venta();
        TimeSpan demora = TimeSpan.FromMilliseconds(200);
        ResultadoDeGeneracion[] resultados = await Task.WhenAll(
            Instancia(directorio, "instancia-1", demora).GenerarAsync(venta, default),
            Instancia(directorio, "instancia-2", demora).GenerarAsync(venta, default));
        Exigir(resultados.Count(resultado => resultado.Nuevo) == 1, "Solo una instancia lo publica");
        Exigir(Directory.GetFiles(directorio).Length == 1, "Queda un único archivo, sin temporales");
    }

    private static async Task SeisVentas(string directorio)
    {
        GeneracionDeComprobantes[] instancias =
        {
            Instancia(directorio, "a"), Instancia(directorio, "b"), Instancia(directorio, "c")
        };
        IEnumerable<Task<ResultadoDeGeneracion>> trabajos = Enumerable.Range(0, 6)
            .Select(indice => instancias[indice % 3].GenerarAsync(ComprobanteDeVentaTests.Venta(), default));
        ResultadoDeGeneracion[] resultados = await Task.WhenAll(trabajos);
        Exigir(resultados.All(resultado => resultado.Nuevo), "Cada venta genera el suyo");
        Exigir(Directory.GetFiles(directorio, "*.txt").Length == 6, "Hay seis comprobantes");
    }

    private static async Task EnDirectorio(Func<string, Task> prueba)
    {
        string directorio = Path.Combine(Path.GetTempPath(), "edison-comprobantes-" + Guid.NewGuid().ToString("N"));
        try
        {
            await prueba(directorio);
        }
        finally
        {
            Directory.Delete(directorio, recursive: true);
        }
    }
}
