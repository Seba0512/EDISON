using Common;
using Servidor.Dominio.Servicios;

namespace Servidor;

// Un problema de disco no es un error de red ni de protocolo. Con su propia excepción el ejecutor
// lo rechaza sin cerrar la conexión y sin confundirlo con un corte de red.
internal sealed class AlmacenDeImagenesException : Exception
{
    public AlmacenDeImagenesException(string mensaje, Exception causaOriginal)
        : base(mensaje, causaOriginal)
    {
    }
}

internal sealed class ImagenesEnDisco : IImagenesDeModelos
{
    private const string NoSePudoGuardar =
        "No se pudo guardar la imagen en el servidor. Intente nuevamente.";

    // Los FileStream se abren con useAsync: true, así ReadAsync/WriteAsync son I/O asincrónico real.
    private const int TamañoDeBuffer = 4096;
    private const int SinBuffer = 0;
    private const string SufijoTemporal = ".tmp";
    // Distinto del de los temporales de subida: estos no se borran al arrancar, porque si el proceso
    // murió en medio de una baja no se sabe si la base llegó a confirmarla.
    private const string SufijoDeBaja = ".baja";

    private static readonly string[] ExtensionesPermitidas = { ".png", ".jpg", ".jpeg" };

    // Windows no permite estos nombres de archivo ni siquiera con extensión.
    private static readonly HashSet<string> NombresReservados = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly StringComparison ComparacionDeRutas =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _directorio;

    public ImagenesEnDisco(string directorio)
    {
        _directorio = Path.GetFullPath(directorio);
        Directory.CreateDirectory(_directorio);
    }

    public static string ValidarNombre(string nombrePropuesto)
    {
        string nombre = (nombrePropuesto ?? string.Empty).Trim();
        if (nombre.Length == 0)
        {
            throw new ProtocoloException("El nombre de archivo no puede estar vacío");
        }

        if (Path.IsPathRooted(nombre) || nombre.Contains('/') || nombre.Contains('\\'))
        {
            throw new ProtocoloException("Se esperaba un nombre de archivo sin directorios");
        }

        string nombreSinExtension = Path.GetFileNameWithoutExtension(nombre);
        if (NombresReservados.Contains(nombreSinExtension))
        {
            throw new ProtocoloException($"'{nombre}' es un nombre de archivo reservado");
        }

        string extension = Path.GetExtension(nombre).ToLowerInvariant();
        if (!ExtensionesPermitidas.Contains(extension))
        {
            throw new ProtocoloException(
                $"La extensión '{extension}' no está permitida (use {string.Join(", ", ExtensionesPermitidas)})");
        }

        return nombre;
    }

    // El contenido lo escribe quien llama, directo sobre el archivo: en la subida, la sesión a
    // medida que llegan las partes. Así la imagen nunca se junta entera en memoria.
    public async Task GuardarAsync(string nombreArchivo, Func<Stream, Task> escribirContenido)
    {
        string ruta = RutaDe(nombreArchivo);
        // Se escribe a un .tmp y luego se mueve, para no dejar una imagen a medias si falla la copia.
        string rutaTemporal = ruta + SufijoTemporal;
        try
        {
            await using (FileStream destino = CrearTemporal(rutaTemporal))
            {
                await EscribirContenidoAsync(destino, escribirContenido);
            }

            Mover(rutaTemporal, ruta);
        }
        finally
        {
            IntentarBorrarArchivo(rutaTemporal);
        }
    }

    public Stream AbrirLectura(string nombreArchivo)
    {
        try
        {
            // FileShare.Delete permite borrar la imagen mientras otro cliente todavía la descarga.
            return new FileStream(
                RutaDe(nombreArchivo), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, TamañoDeBuffer, useAsync: true);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            // Pasa, por ejemplo, si otro cliente reemplazó o borró la imagen justo antes.
            throw new AlmacenDeImagenesException(
                "La imagen no está disponible en este momento. Intente nuevamente.", excepcion);
        }
    }

    public void Eliminar(string nombreArchivo)
    {
        if (nombreArchivo.Length == 0)
        {
            return;
        }

        string ruta = RutaDe(nombreArchivo);
        try
        {
            File.Delete(ruta);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            throw new AlmacenDeImagenesException("No se pudo eliminar la imagen del servidor.", excepcion);
        }
    }

    // Apartar es renombrar: es atómico y no copia nada, así la imagen sigue entera hasta saber si la
    // baja se confirmó en la base.
    public void Apartar(string nombreArchivo)
    {
        if (nombreArchivo.Length == 0)
        {
            return;
        }

        string ruta = RutaDe(nombreArchivo);
        try
        {
            // Sin File.Exists: también se rechazan referencias ausentes o inaccesibles. Nunca se
            // sobrescribe una copia recuperable de una baja anterior.
            File.Move(ruta, ruta + SufijoDeBaja, overwrite: false);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            throw new AlmacenDeImagenesException("No se pudo eliminar la imagen del servidor.", excepcion);
        }
    }

    public bool Descartar(string nombreArchivo)
    {
        if (nombreArchivo.Length == 0)
        {
            return true;
        }

        string apartada = RutaDe(nombreArchivo) + SufijoDeBaja;
        try
        {
            File.Delete(apartada);
            return true;
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            // El DELETE ya se confirmó: se conserva el .baja y se informa la limpieza pendiente.
            Console.Error.WriteLine(
                $"Limpieza pendiente de la imagen apartada '{apartada}'; se reintenta al arrancar: {excepcion.Message}");
            return false;
        }
    }

    public bool Restaurar(string nombreArchivo)
    {
        if (nombreArchivo.Length == 0)
        {
            return true;
        }

        string ruta = RutaDe(nombreArchivo);
        string apartada = ruta + SufijoDeBaja;
        try
        {
            if (File.Exists(ruta))
            {
                if (!File.Exists(apartada))
                {
                    return true; // Ya estaba restaurada.
                }

                // No se puede decidir qué copia es válida: no se sobrescribe ni se borra ninguna.
                Console.Error.WriteLine(
                    $"Conflicto de imagen '{nombreArchivo}': existen el original y su .baja; se conservan para revisión.");
                return false;
            }

            File.Move(apartada, ruta, overwrite: false);
            return true;
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                $"Restauración pendiente de la imagen '{nombreArchivo}'; se reintenta al arrancar: {excepcion.Message}");
            return false;
        }
    }

    // Corre antes de aceptar clientes, así ninguna subida o baja está en curso mientras tanto.
    public void Reconciliar(IReadOnlySet<string> imagenesEnUso)
    {
        // Un bind mount de Windows puede ignorar mayúsculas aunque el servidor corra en Linux.
        HashSet<string> enUso = new(imagenesEnUso, ComparadorDelDirectorio());
        foreach (string ruta in Directory.EnumerateFiles(_directorio))
        {
            string nombre = Path.GetFileName(ruta);
            if (enUso.Contains(nombre))
            {
                continue;
            }

            if (nombre.EndsWith(SufijoDeBaja, StringComparison.Ordinal))
            {
                ResolverBajaInterrumpida(nombre[..^SufijoDeBaja.Length], enUso);
            }
            else
            {
                Console.WriteLine($"Se borra la imagen '{nombre}': ningún modelo la usa.");
                IntentarBorrarArchivo(ruta);
            }
        }

        foreach (string nombre in enUso)
        {
            if (!File.Exists(RutaDe(nombre)))
            {
                Console.Error.WriteLine(
                    $"La imagen referenciada '{nombre}' no está disponible. Revise permisos o restaure una copia; se conserva su referencia.");
            }
        }
    }

    // Arranque después de un cierre inseguro, con la base ya vacía: ningún archivo tiene dueño.
    // Devuelve cuántos no se pudieron borrar.
    public int BorrarTodas()
    {
        int sinBorrar = 0;
        foreach (string ruta in Directory.EnumerateFiles(_directorio))
        {
            if (!IntentarBorrarArchivo(ruta))
            {
                sinBorrar++;
            }
        }

        return sinBorrar;
    }

    // Si el modelo sigue apuntando a la imagen, la baja no llegó a confirmarse y se restaura; si no,
    // la baja se confirmó y la imagen apartada ya no le sirve a nadie.
    private void ResolverBajaInterrumpida(string nombreOriginal, IReadOnlySet<string> imagenesEnUso)
    {
        if (imagenesEnUso.Contains(nombreOriginal))
        {
            Restaurar(nombreOriginal);
        }
        else
        {
            Descartar(nombreOriginal);
        }
    }

    private StringComparer ComparadorDelDirectorio()
    {
        string nombre = $".edison-{Guid.NewGuid():N}.tmp";
        string ruta = RutaDe(nombre);
        bool creada = false;
        try
        {
            using FileStream prueba = new(ruta, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            creada = true;
            return File.Exists(RutaDe(nombre.ToUpperInvariant()))
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            // Sin permisos para comprobarlo se prefiere conservar una posible copia antes que
            // borrar una imagen válida. La limpieza puede requerir revisión al recuperar el disco.
            Console.Error.WriteLine(
                $"No se pudo comprobar la sensibilidad a mayúsculas del directorio; se conserva ante dudas: {excepcion.Message}");
            return StringComparer.OrdinalIgnoreCase;
        }
        finally
        {
            if (creada) IntentarBorrarArchivo(ruta);
        }
    }

    private string RutaDe(string nombreArchivo)
    {
        string ruta = Path.GetFullPath(Path.Combine(_directorio, nombreArchivo));
        ExigirDentroDelDirectorio(ruta);
        return ruta;
    }

    // Frena rutas armadas con ".." o separadores que intenten salirse de la carpeta de imágenes.
    private void ExigirDentroDelDirectorio(string rutaCompleta)
    {
        string raizConSeparador = Path.EndsInDirectorySeparator(_directorio)
            ? _directorio
            : _directorio + Path.DirectorySeparatorChar;
        if (!rutaCompleta.StartsWith(raizConSeparador, ComparacionDeRutas))
        {
            throw new ProtocoloException("La ruta del archivo queda fuera del directorio permitido");
        }
    }

    private static FileStream CrearTemporal(string rutaTemporal)
    {
        try
        {
            // Sin buffer: las partes ya llegan de a 32 KiB, y así una falla del disco aparece en la
            // escritura de esa parte, donde se la atrapa, y no recién al cerrar el archivo.
            return new FileStream(
                rutaTemporal, FileMode.Create, FileAccess.Write, FileShare.None,
                SinBuffer, useAsync: true);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            throw new AlmacenDeImagenesException(NoSePudoGuardar, excepcion);
        }
    }

    // Solo una falla del disco se informa como error del almacén. Un corte de red a mitad de la
    // subida sigue de largo, porque esa conexión ya no puede recibir una respuesta.
    private static async Task EscribirContenidoAsync(
        Stream destino, Func<Stream, Task> escribirContenido)
    {
        try
        {
            await escribirContenido(destino);
        }
        catch (ArchivoLocalException excepcion)
        {
            throw new AlmacenDeImagenesException(NoSePudoGuardar, excepcion);
        }
    }

    private static void Mover(string rutaTemporal, string ruta)
    {
        try
        {
            File.Move(rutaTemporal, ruta, overwrite: true);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            throw new AlmacenDeImagenesException(NoSePudoGuardar, excepcion);
        }
    }

    // Limpieza de mejor esfuerzo (temporales e imágenes sin uso): una falla solo se registra.
    private static bool IntentarBorrarArchivo(string ruta)
    {
        try
        {
            // Delete ya tolera un archivo ausente; Exists podría ocultar un error de permisos.
            File.Delete(ruta);
            return true;
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"No se pudo borrar el archivo '{ruta}': {excepcion.Message}");
            return false;
        }
    }
}
