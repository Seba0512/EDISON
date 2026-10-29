namespace Servidor;

// Archivo que existe mientras el servidor corre. El cierre ordenado lo retira al final de su
// secuencia; si al arrancar ya está, la ejecución anterior no completó su ciclo (fallo de arranque,
// proceso matado, corte de energía): queda un cierre inseguro por tratar. Un proceso que muere no
// puede ejecutar nada, así que lo que corresponda hacer se decide en el arranque siguiente.
// Vive en la carpeta de comprobantes, montada desde el equipo. Su limpieza excluye esta marca:
// debe sobrevivir incluso si la base ya se vació pero quedan archivos sin borrar.
internal sealed class MarcaDeEjecucion
{
    internal const string NombreDeArchivo = ".servidor-en-ejecucion";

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
