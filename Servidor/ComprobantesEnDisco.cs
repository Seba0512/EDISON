using System.Globalization;
using System.Text;
using Common;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;

namespace Servidor;

// Un comprobante que todavía no está en disco no es un error del dominio ni de red: el ejecutor lo
// rechaza sin cerrar la conexión.
internal sealed class ComprobanteNoDisponibleException : Exception
{
    public ComprobanteNoDisponibleException(string mensaje, Exception causaOriginal)
        : base(mensaje, causaOriginal)
    {
    }
}

// Escribe un nombre legible por comprador/modelo/número; conserva los GUID históricos. El
// comprobante no pasa por ningún serializador.
internal sealed class ComprobantesEnDisco : IGeneradorDeComprobantes
{
    private const string FormatoDeFecha = "dd-MM-yyyy HH:mm:ss";
    private const int TamañoDeBuffer = 4096;

    private static readonly UTF8Encoding Codificacion = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly StringComparison ComparacionDeRutas =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Los que Windows no admite en un nombre de carpeta, más el propio '%' de los escapes.
    private static readonly HashSet<char> CaracteresQueSeEscapan =
        new("<>:\"/\\|?*%".Concat(Enumerable.Range(0, 32).Select(valor => (char)valor)));

    private static readonly HashSet<string> NombresReservados = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly string _directorio;
    private readonly RecuperacionDeComprobantes _recuperacion;
    // Coordina la publicación y la limpieza de temporales de esta instancia, sin tomar el candado
    // del dominio. El servidor compone un único generador de comprobantes.
    private readonly SemaphoreSlim _publicacion = new(1, 1);

    public ComprobantesEnDisco(string directorio)
    {
        _directorio = Path.GetFullPath(directorio);
        _recuperacion = new RecuperacionDeComprobantes(_directorio);
    }

    public Task RecuperarAsync(IReadOnlyList<DatosDeComprobante> comprobantes, CancellationToken token = default)
        => _recuperacion.EjecutarAsync(comprobantes, GenerarAsync, token);

    public async Task GenerarAsync(DatosDeComprobante comprobante, CancellationToken token = default)
    {
        await _publicacion.WaitAsync(token);
        try
        {
            string carpeta = CarpetaDe(comprobante.NombreSolicitante);
            Directory.CreateDirectory(carpeta);
            string ruta = RutaDe(comprobante);
            ExigirDentroDelDirectorio(Path.GetFullPath(ruta));
            LimpiarTemporales(carpeta, Path.GetFileName(ruta));
            string texto = ArmarTexto(comprobante);
            if (File.Exists(ruta))
            {
                await VerificarExistenteAsync(ruta, texto, token);
                return;
            }

            // El temporal de cada intento tiene nombre propio; el definitivo se publica sin sobrescribir.
            string temporal = $"{ruta}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (FileStream destino = new(
                    temporal, FileMode.CreateNew, FileAccess.Write, FileShare.None, TamañoDeBuffer, useAsync: true))
                {
                    await destino.WriteAsync(Codificacion.GetBytes(texto), token);
                    await destino.FlushAsync(token);
                }

                token.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporal, ruta, overwrite: false);
                }
                catch (IOException) when (File.Exists(ruta))
                {
                    // Otro publicador pudo llegar primero. Se conserva el definitivo y se verifica.
                    await VerificarExistenteAsync(ruta, texto, token);
                }
            }
            finally
            {
                IntentarBorrarTemporal(temporal);
            }
        }
        finally
        {
            _publicacion.Release();
        }
    }

    // La descarga usa la misma ruta que la publicación y el archivo viaja por partes igual que una
    // imagen. Si la escritura falló y el comprobante quedó pendiente, se informa sin inventarlo.
    public (string Nombre, Stream Contenido) AbrirLectura(DatosDeComprobante comprobante)
    {
        string ruta = RutaDe(comprobante);
        try
        {
            FileStream contenido = new(
                ruta, FileMode.Open, FileAccess.Read, FileShare.Read, TamañoDeBuffer, useAsync: true);
            return (Path.GetFileName(ruta), contenido);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            throw new ComprobanteNoDisponibleException(
                "El comprobante todavía no está disponible en el servidor; se regenera al reiniciarlo.",
                excepcion);
        }
    }

    // Arranque después de un cierre inseguro, con la base ya vacía: los comprobantes pertenecen a
    // reservas que ya no existen y, si quedaran, chocarían con la numeración de las próximas.
    // Devuelve cuántas entradas no se pudieron borrar.
    public int BorrarTodos()
    {
        if (!Directory.Exists(_directorio))
        {
            return 0;
        }

        int sinBorrar = 0;
        foreach (string entrada in Directory.EnumerateFileSystemEntries(_directorio))
        {
            // La marca coordina la recuperación completa, no es un comprobante. Borrarla acá
            // perdería el reintento si falla esta limpieza o la de imágenes, incluso tras el commit SQL.
            if (string.Equals(Path.GetFileName(entrada), MarcaDeEjecucion.NombreDeArchivo,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(entrada))
                {
                    Directory.Delete(entrada, recursive: true);
                }
                else
                {
                    File.Delete(entrada);
                }
            }
            catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"No se pudo borrar '{entrada}': {excepcion.Message}");
                sinBorrar++;
            }
        }

        return sinBorrar;
    }

    private static async Task VerificarExistenteAsync(string ruta, string texto, CancellationToken token)
    {
        bool coincide = new FileInfo(ruta).Length == Codificacion.GetByteCount(texto)
            && await File.ReadAllTextAsync(ruta, Codificacion, token) == texto;
        if (!coincide)
        {
            // También puede ser un formato o zona horaria anterior: nunca se reemplaza a ciegas.
            Console.Error.WriteLine(
                $"El comprobante '{ruta}' ya existe con otro contenido o formato; se conserva para revisión.");
        }
    }

    internal string RutaDe(DatosDeComprobante comprobante)
    {
        string nombre = comprobante.NumeroComprobante is long numero
            ? NombreNumerado(comprobante, numero)
            : $"{comprobante.IdReserva}.txt";
        string ruta = Path.GetFullPath(Path.Combine(CarpetaDe(comprobante.NombreSolicitante), nombre));
        ExigirDentroDelDirectorio(ruta);
        return ruta;
    }

    private static string NombreNumerado(DatosDeComprobante comprobante, long numero)
    {
        if (numero <= 0) throw new ArgumentOutOfRangeException(nameof(numero));
        string usuario = CarpetaPara(comprobante.NombreSolicitante);
        string modelo = CarpetaPara(comprobante.NombreModelo);
        string correlativo = numero.ToString("D3", CultureInfo.InvariantCulture);
        string nombre = $"{usuario} - {modelo} - {correlativo}.txt";
        // Reserva también espacio para el sufijo único del archivo temporal.
        if (Codificacion.GetByteCount(nombre) <= 210) return nombre;

        // Los escapes o Unicode pueden superar el límite del filesystem. Solo en esos extremos
        // se acorta el texto y se conserva el GUID completo para no crear colisiones por truncado.
        return $"{Acortar(usuario, 50)} - {Acortar(modelo, 90)} - {correlativo} - {comprobante.IdReserva}.txt";
    }

    private static string Acortar(string texto, int maximoBytes)
    {
        StringBuilder resultado = new();
        int bytes = 0;
        foreach (Rune caracter in texto.EnumerateRunes())
        {
            if (bytes + caracter.Utf8SequenceLength > maximoBytes) break;
            resultado.Append(caracter.ToString());
            bytes += caracter.Utf8SequenceLength;
        }
        return resultado.ToString();
    }

    private static void LimpiarTemporales(string carpeta, string nombreArchivo)
    {
        // Compatibilidad con el temporal anterior y con los nuevos de nombre único.
        IntentarBorrarTemporal(Path.Combine(carpeta, $"{nombreArchivo}.tmp"));
        foreach (string ruta in Directory.EnumerateFiles(carpeta, $"{nombreArchivo}.*.tmp"))
        {
            IntentarBorrarTemporal(ruta);
        }
    }

    private static void IntentarBorrarTemporal(string ruta)
    {
        try
        {
            File.Delete(ruta);
        }
        catch (Exception excepcion) when (excepcion is IOException or UnauthorizedAccessException)
        {
            // La limpieza no debe ocultar el error de escritura o publicación que la originó.
            Console.Error.WriteLine($"No se pudo limpiar el temporal '{ruta}': {excepcion.Message}");
        }
    }

    private string CarpetaDe(string nombreUsuario)
    {
        string carpeta = Path.GetFullPath(Path.Combine(_directorio, CarpetaPara(nombreUsuario)));
        ExigirDentroDelDirectorio(carpeta);
        return carpeta;
    }

    // Toda identidad aceptada tiene su carpeta. Lo normal es usar el nombre tal cual, porque el
    // registro solo acepta nombres que sirven como carpeta. Uno que no sirve (por ejemplo, de un
    // usuario registrado antes de esa regla) se escribe con escapes %XXXX. Como el '%' también se
    // escapa, un nombre usado tal cual nunca coincide con uno escapado.
    private static string CarpetaPara(string nombreUsuario)
    {
        return EsCarpetaValida(nombreUsuario) ? nombreUsuario : ConEscapes(nombreUsuario);
    }

    // Criterio de Windows, el más estricto, en cualquier sistema: así la carpeta de un usuario es la
    // misma corra donde corra el servidor.
    private static bool EsCarpetaValida(string nombre)
    {
        return nombre.Length > 0
               && !nombre.Any(CaracteresQueSeEscapan.Contains)
               && nombre[0] is not ('.' or ' ')
               && nombre[^1] is not ('.' or ' ')
               && !EsReservado(nombre);
    }

    private static string ConEscapes(string nombre)
    {
        bool reservado = EsReservado(nombre);
        StringBuilder carpeta = new(nombre.Length);
        for (int indice = 0; indice < nombre.Length; indice++)
        {
            char caracter = nombre[indice];
            bool enUnExtremo = indice == 0 || indice == nombre.Length - 1;
            bool escapar = CaracteresQueSeEscapan.Contains(caracter)
                           || (enUnExtremo && caracter is '.' or ' ')
                           || (indice == 0 && reservado);
            carpeta.Append(escapar ? $"%{(int)caracter:X4}" : caracter);
        }

        return carpeta.ToString();
    }

    private static bool EsReservado(string nombre)
    {
        return NombresReservados.Contains(nombre.Split('.')[0].TrimEnd());
    }

    // Segunda barrera: aunque la validación del nombre falle, la ruta final tiene que quedar adentro.
    private void ExigirDentroDelDirectorio(string rutaCompleta)
    {
        string raizConSeparador = Path.EndsInDirectorySeparator(_directorio)
            ? _directorio
            : _directorio + Path.DirectorySeparatorChar;
        if (!rutaCompleta.StartsWith(raizConSeparador, ComparacionDeRutas))
        {
            throw new ProtocoloException("La ruta del comprobante queda fuera del directorio permitido");
        }
    }

    private static string ArmarTexto(DatosDeComprobante comprobante)
    {
        StringBuilder texto = new();
        texto.AppendLine("COMPROBANTE DE RESERVA");
        texto.AppendLine($"Id de la reserva: {comprobante.IdReserva}");
        texto.AppendLine($"Usuario: {comprobante.NombreSolicitante}");
        texto.AppendLine($"Modelo: {comprobante.NombreModelo}");
        texto.AppendLine($"Precio: {comprobante.Precio.ToString("0.00", CultureInfo.InvariantCulture)}");
        texto.AppendLine($"Fecha de solicitud: {EnHoraLocal(comprobante.FechaSolicitud)}");
        texto.AppendLine($"Fecha de confirmación: {EnHoraLocal(comprobante.FechaAprobacion)}");
        return texto.ToString();
    }

    // Las fechas se guardan en UTC y se convierten a hora local solo para mostrarlas.
    private static string EnHoraLocal(DateTime fechaUtc)
    {
        return fechaUtc.ToLocalTime().ToString(FormatoDeFecha, CultureInfo.InvariantCulture);
    }
}
