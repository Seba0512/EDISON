using System.Globalization;
using System.Text;
using Common;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;

namespace Servidor;

// Escribe DIRECTORIO_COMPROBANTES/<usuario>/<idReserva>.txt. El texto se arma a mano: el
// comprobante no pasa por ningún serializador.
internal sealed class ComprobantesEnDisco : IGeneradorDeComprobantes
{
    private const string FormatoDeFecha = "dd-MM-yyyy HH:mm:ss";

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
    // Coordina la publicación y la limpieza de temporales de esta instancia, sin tomar el candado
    // del dominio. El servidor compone un único generador de comprobantes.
    private readonly SemaphoreSlim _publicacion = new(1, 1);

    public ComprobantesEnDisco(string directorio)
    {
        _directorio = Path.GetFullPath(directorio);
    }

    public async Task GenerarAsync(DatosDeComprobante comprobante, CancellationToken token = default)
    {
        await _publicacion.WaitAsync(token);
        try
        {
            string carpeta = CarpetaDe(comprobante.NombreSolicitante);
            Directory.CreateDirectory(carpeta);
            string ruta = Path.Combine(carpeta, $"{comprobante.IdReserva}.txt");
            ExigirDentroDelDirectorio(Path.GetFullPath(ruta));
            LimpiarTemporales(carpeta, comprobante.IdReserva);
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
                    temporal, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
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

    private static void LimpiarTemporales(string carpeta, Guid idReserva)
    {
        // Compatibilidad con el temporal anterior y con los nuevos de nombre único.
        IntentarBorrarTemporal(Path.Combine(carpeta, $"{idReserva}.txt.tmp"));
        foreach (string ruta in Directory.EnumerateFiles(carpeta, $"{idReserva}.txt.*.tmp"))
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
        DateTime local = fechaUtc.ToLocalTime();
        TimeSpan desfase = TimeZoneInfo.Local.GetUtcOffset(fechaUtc);
        string signo = desfase < TimeSpan.Zero ? "-" : "+";
        return $"{local.ToString(FormatoDeFecha, CultureInfo.InvariantCulture)} " +
               $"(UTC{signo}{desfase.Duration():hh\\:mm}, {TimeZoneInfo.Local.Id})";
    }
}
