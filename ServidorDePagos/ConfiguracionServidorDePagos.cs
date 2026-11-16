using System.Text;
using Common;
using Contratos.Webhooks;
using MySqlConnector;

namespace ServidorDePagos;

// Todo lo que depende del entorno llega por variables de entorno (§11.3), igual que en el servidor
// principal, y se valida al arrancar. Los valores por defecto sirven para correrlo fuera de Docker
// contra servicios locales; los secretos no tienen valor por defecto.
internal sealed class ConfiguracionServidorDePagos
{
    private const string CadenaDeConexionPorDefecto =
        "Server=127.0.0.1;Port=3306;Database=pagos;User=edison;Password=edison;CharSet=utf8mb4";
    private const string UrlPrincipalPorDefecto = "http://localhost:5001";
    private const string UrlWebhookPrincipalPorDefecto = "http://localhost:5002/webhooks/pagos";
    private const int BytesMinimosDeLaClaveJwt = 32;
    private const int DemoraMaximaEnSegundos = 300;

    public string CadenaDeConexion { get; private init; } = string.Empty;
    public Uri UrlPrincipalGrpc { get; private init; } = null!;
    public OpcionesJwt Jwt { get; private init; } = null!;
    public TimeSpan DemoraDeProcesamiento { get; private init; }
    public Uri UrlWebhookPrincipal { get; private init; } = null!;
    public FirmaDeWebhook FirmaDelWebhook { get; private init; } = null!;
    // SGP4: PAGOS_NOTIFICAR=false apaga el aviso automático; el manual sigue disponible.
    public bool NotificacionAutomatica { get; private init; }
    public PoliticaDeUrlDeWebhook UrlsDeComprobantePermitidas { get; private init; } = null!;

    public static ConfiguracionServidorDePagos Cargar()
    {
        return new ConfiguracionServidorDePagos
        {
            CadenaDeConexion = LeerCadenaDeConexion(),
            UrlPrincipalGrpc = LeerUrl("PRINCIPAL_GRPC_URL", UrlPrincipalPorDefecto),
            Jwt = new OpcionesJwt(
                LeerClaveJwt(),
                ConfiguracionDeLaAplicacion.Leer("JWT_EMISOR", "edison"),
                ConfiguracionDeLaAplicacion.Leer("JWT_AUDIENCIA", "edison-web")),
            DemoraDeProcesamiento = LeerDemora(),
            UrlWebhookPrincipal = LeerUrl("PRINCIPAL_WEBHOOK_URL", UrlWebhookPrincipalPorDefecto),
            FirmaDelWebhook = LeerFirmaDelWebhook(),
            NotificacionAutomatica = ConfiguracionDeLaAplicacion.LeerBooleano("PAGOS_NOTIFICAR", true),
            UrlsDeComprobantePermitidas = PoliticaDeUrlDeWebhook.Cargar()
        };
    }

    // El mismo secreto que usa SP para verificar (§8.3). Obligatorio aunque PAGOS_NOTIFICAR=false:
    // el reenvío manual también firma.
    private static FirmaDeWebhook LeerFirmaDelWebhook()
    {
        try
        {
            return new FirmaDeWebhook(ConfiguracionDeLaAplicacion.Leer("WEBHOOK_SECRETO"));
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException($"La variable 'WEBHOOK_SECRETO' no es válida: {excepcion.Message}");
        }
    }

    // Se valida al arrancar: una cadena mal formada se informa como configuración inválida y no
    // como una excepción de .NET la primera vez que se abre una conexión.
    private static string LeerCadenaDeConexion()
    {
        string cadena = ConfiguracionDeLaAplicacion.Leer(
            "MYSQL_CADENA_CONEXION", CadenaDeConexionPorDefecto);
        try
        {
            _ = new MySqlConnectionStringBuilder(cadena);
            return cadena;
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException(
                "La variable 'MYSQL_CADENA_CONEXION' no es una cadena de conexión válida: " +
                excepcion.Message);
        }
    }

    private static Uri LeerUrl(string clave, string defecto)
    {
        string valor = ConfiguracionDeLaAplicacion.Leer(clave, defecto);
        if (Uri.TryCreate(valor, UriKind.Absolute, out Uri? url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
        {
            return url;
        }

        throw new ConfiguracionInvalidaException($"La variable '{clave}' debe ser una URL http o https");
    }

    // HS256 necesita una clave de al menos 256 bits. Es la misma que usa el servidor web para firmar.
    private static string LeerClaveJwt()
    {
        string clave = ConfiguracionDeLaAplicacion.Leer("JWT_CLAVE");
        if (Encoding.UTF8.GetByteCount(clave) < BytesMinimosDeLaClaveJwt)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'JWT_CLAVE' debe tener al menos {BytesMinimosDeLaClaveJwt} caracteres");
        }

        return clave;
    }

    private static TimeSpan LeerDemora()
    {
        int segundos = ConfiguracionDeLaAplicacion.LeerEntero("PAGOS_DEMORA_SEGUNDOS", 5);
        if (segundos is < 0 or > DemoraMaximaEnSegundos)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'PAGOS_DEMORA_SEGUNDOS' debe estar entre 0 y {DemoraMaximaEnSegundos}");
        }

        return TimeSpan.FromSeconds(segundos);
    }
}

// Parámetros del JWT que emite el servidor web de ventas y valida este servicio (§8.2).
internal sealed record OpcionesJwt(string Clave, string Emisor, string Audiencia);
