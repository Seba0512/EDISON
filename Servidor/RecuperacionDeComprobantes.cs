using System.Text;
using Servidor.Dominio.Entidades;

namespace Servidor;

// El cursor indica el último intento terminado, no un comprobante definitivamente resuelto.
// Cada ejecución da como máximo una vuelta: los errores también se vuelven a visitar.
internal sealed class RecuperacionDeComprobantes
{
    internal const string NombreDeArchivo = ".recuperacion-comprobantes";
    private static readonly TimeSpan TiempoDeGuardado = TimeSpan.FromSeconds(1);
    private readonly string _ruta;
    private readonly SemaphoreSlim _recorrido = new(1, 1);

    internal RecuperacionDeComprobantes(string directorio)
    {
        _ruta = Path.Combine(Path.GetFullPath(directorio), NombreDeArchivo);
    }

    internal async Task EjecutarAsync(
        IReadOnlyList<DatosDeComprobante> comprobantes,
        Func<DatosDeComprobante, CancellationToken, Task> generar,
        CancellationToken token)
    {
        await _recorrido.WaitAsync(token);
        int examinados = 0;
        int terminados = 0;
        int fallidos = 0;
        Guid? ultimo = null;
        try
        {
            token.ThrowIfCancellationRequested();
            ultimo = await LeerAsync(token);
            // Guid.CompareTo define el mismo orden en Windows y Linux. No depende del orden SQL,
            // de fechas empatadas ni de que la fila del cursor todavía exista.
            DatosDeComprobante[] ordenados = comprobantes.OrderBy(c => c.IdReserva).ToArray();
            IEnumerable<DatosDeComprobante> vuelta = ultimo is Guid cursor
                ? ordenados.Where(c => c.IdReserva.CompareTo(cursor) > 0)
                    .Concat(ordenados.Where(c => c.IdReserva.CompareTo(cursor) <= 0))
                : ordenados;
            foreach (DatosDeComprobante comprobante in vuelta)
            {
                token.ThrowIfCancellationRequested();
                examinados++;
                try
                {
                    await generar(comprobante, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Si ya hubo avance, el interrumpido recibe todo el presupuesto la próxima vez.
                    // Si él solo lo agotó, cede el turno. Se espera su cancelación y limpieza antes
                    // de guardar; ninguna tarea ni temporal queda trabajando por detrás.
                    if (terminados == 0)
                    {
                        await GuardarAsync(comprobante.IdReserva);
                        ultimo = comprobante.IdReserva;
                    }
                    throw;
                }
                catch (Exception error)
                {
                    fallidos++;
                    Console.Error.WriteLine(
                        $"No se pudo recuperar el comprobante de la reserva {comprobante.IdReserva}; " +
                        $"se reintentará en otra vuelta: {error.Message}");
                }

                // Incluso si venció el presupuesto justo después de publicar, se conserva ese
                // resultado antes de ceder el turno. Fallar el guardado detiene el recorrido.
                await GuardarAsync(comprobante.IdReserva);
                ultimo = comprobante.IdReserva;
                terminados++;
            }

            if (ordenados.Length == 0)
            {
                await GuardarAsync(null);
                ultimo = null;
            }
            Console.WriteLine("Recuperación de comprobantes: recorrido completo.");
        }
        finally
        {
            _recorrido.Release();
            Console.WriteLine(
                $"Recuperación de comprobantes: examinados={examinados}, intentos terminados={terminados}, " +
                $"fallidos={fallidos}, cursor={ultimo?.ToString() ?? "inicio"}.");
        }
    }

    private async Task<Guid?> LeerAsync(CancellationToken token)
    {
        try
        {
            // El estado válido contiene solo un GUID (o está vacío). No cargar un archivo corrupto
            // de tamaño arbitrario; un temporal interrumpido nunca se toma como cursor publicado.
            if (new FileInfo(_ruta).Length <= 36)
            {
                string texto = await File.ReadAllTextAsync(_ruta, token);
                if (texto.Length == 0) return null;
                if (Guid.TryParseExact(texto, "D", out Guid id)) return id;
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        Console.Error.WriteLine("El cursor de comprobantes no es válido; se reinicia el recorrido y se reemplazará al avanzar.");
        return null;
    }

    private async Task GuardarAsync(Guid? ultimo)
    {
        // El intento ya terminó: el guardado tiene su propio límite breve, incluso cuando se agotó
        // el presupuesto o se pidió cerrar. El límite, como el de generación, es cooperativo.
        using CancellationTokenSource guardado = new(TiempoDeGuardado);
        string temporal = _ruta + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ruta)!);
            await using (FileStream archivo = new(temporal, FileMode.Create, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await archivo.WriteAsync(Encoding.UTF8.GetBytes(ultimo?.ToString() ?? ""), guardado.Token);
                await archivo.FlushAsync(guardado.Token);
            }
            guardado.Token.ThrowIfCancellationRequested();
            File.Move(temporal, _ruta, overwrite: true);
        }
        catch (OperationCanceledException error)
        {
            throw new IOException("Se agotó el tiempo para guardar el cursor de comprobantes.", error);
        }
        finally
        {
            try { File.Delete(temporal); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"No se pudo limpiar el temporal del cursor de comprobantes: {error.Message}");
            }
        }
    }
}
