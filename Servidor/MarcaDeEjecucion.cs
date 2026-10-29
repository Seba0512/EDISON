namespace Servidor;

// Archivo que existe mientras el servidor corre. El cierre ordenado lo retira al final de su
// secuencia; si al arrancar ya está, el proceso anterior murió sin cerrar (ventana cerrada, proceso
// matado, corte de energía): un cierre inseguro. Un proceso que muere no puede ejecutar nada, así que
// lo que corresponda hacer ante ese cierre se decide en el arranque siguiente.
// Vive en la carpeta de comprobantes porque está montada desde el equipo y nadie la recorre al
// arrancar; en la de imágenes la reconciliación lo borraría como un archivo sin uso.
internal sealed class MarcaDeEjecucion
{
    private const string NombreDeArchivo = ".servidor-en-ejecucion";

    private readonly string _ruta;

    public MarcaDeEjecucion(string directorio)
    {
        _ruta = Path.Combine(Path.GetFullPath(directorio), NombreDeArchivo);
    }

    public bool QuedoDeUnCierreInseguro()
    {
        return File.Exists(_ruta);
    }

    public void Poner()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_ruta)!);
        File.WriteAllText(_ruta, $"Servidor iniciado {DateTime.UtcNow:O}{Environment.NewLine}");
    }

    // Si no se puede quitar, el próximo arranque lo tomará como cierre inseguro: se avisa para que
    // no sorprenda.
    public void Quitar()
    {
        try
        {
            File.Delete(_ruta);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                $"No se pudo quitar la marca de ejecución '{_ruta}': {excepcion.Message}. " +
                "El próximo arranque lo tomará como un cierre inseguro.");
        }
    }
}
