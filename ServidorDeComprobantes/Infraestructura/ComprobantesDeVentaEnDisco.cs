using System.Text;
using ServidorDeComprobantes.Aplicacion;

namespace ServidorDeComprobantes.Infraestructura;

// Escritura atómica en el volumen compartido por todas las instancias: primero un temporal con
// nombre único y después File.Move sin sobrescribir. Nadie lee nunca un comprobante a medio
// escribir, y si dos instancias llegan a la vez solo una publica el definitivo.
internal sealed class ComprobantesDeVentaEnDisco : IComprobantesDeVenta
{
    private const int TamañoDeBuffer = 4096;
    private static readonly UTF8Encoding Codificacion = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _directorio;

    public ComprobantesDeVentaEnDisco(string directorio)
    {
        _directorio = Path.GetFullPath(directorio);
        Directory.CreateDirectory(_directorio);
    }

    public bool Existe(string nombreDeArchivo) => File.Exists(RutaDe(nombreDeArchivo));

    public async Task<bool> GuardarAsync(string nombreDeArchivo, string texto, CancellationToken token)
    {
        string ruta = RutaDe(nombreDeArchivo);
        string temporal = $"{ruta}.{Guid.NewGuid():N}.tmp";
        try
        {
            await EscribirAsync(temporal, texto, token);
            return Publicar(temporal, ruta);
        }
        finally
        {
            File.Delete(temporal);
        }
    }

    private static async Task EscribirAsync(string ruta, string texto, CancellationToken token)
    {
        await using FileStream destino = new(ruta, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            TamañoDeBuffer, useAsync: true);
        await destino.WriteAsync(Codificacion.GetBytes(texto), token);
        await destino.FlushAsync(token);
    }

    private static bool Publicar(string temporal, string ruta)
    {
        try
        {
            File.Move(temporal, ruta, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(ruta))
        {
            return false;
        }
    }

    // El nombre lo arma el dominio con la fecha y el id de la venta; igual se exige que sea un
    // nombre de archivo simple, para que nunca quede fuera del directorio.
    private string RutaDe(string nombreDeArchivo)
    {
        if (Path.GetFileName(nombreDeArchivo) != nombreDeArchivo || nombreDeArchivo.Length == 0)
        {
            throw new ArgumentException($"Nombre de comprobante inválido: '{nombreDeArchivo}'",
                nameof(nombreDeArchivo));
        }

        return Path.Combine(_directorio, nombreDeArchivo);
    }
}
