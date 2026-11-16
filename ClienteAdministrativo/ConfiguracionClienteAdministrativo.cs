using Common;

namespace ClienteAdministrativo;

// Todo lo que depende del entorno llega por variables de entorno y se valida al arrancar (§11.3).
// Las URL apuntan por defecto a localhost, así el ejecutable de Windows corre contra los puertos
// que publica el Compose sin recompilar (trampa 17). El token no tiene valor por defecto: sin él
// siguen disponibles las estadísticas y solo se deshabilita el cambio de precio.
internal sealed class ConfiguracionClienteAdministrativo
{
    public const string VariableEstadisticas = "ESTADISTICAS_URL";
    public const string VariablePrincipal = "PRINCIPAL_GRPC_URL";
    public const string VariableToken = "ADMIN_TOKEN";

    private const string UrlEstadisticasPorDefecto = "http://localhost:5003";
    private const string UrlPrincipalPorDefecto = "http://localhost:5001";

    private ConfiguracionClienteAdministrativo(Uri estadisticas, Uri principal, string token)
    {
        UrlEstadisticas = estadisticas;
        UrlPrincipal = principal;
        TokenDeAdministracion = token;
    }

    public Uri UrlEstadisticas { get; }
    public Uri UrlPrincipal { get; }

    // Vacío si no se configuró. No se muestra nunca por consola.
    public string TokenDeAdministracion { get; }

    public static ConfiguracionClienteAdministrativo Cargar()
    {
        return new ConfiguracionClienteAdministrativo(
            LeerUrl(VariableEstadisticas, UrlEstadisticasPorDefecto),
            LeerUrl(VariablePrincipal, UrlPrincipalPorDefecto),
            ConfiguracionDeLaAplicacion.Leer(VariableToken, string.Empty).Trim());
    }

    // gRPC sin TLS (h2c) usa http://; https:// queda admitido por si un servicio publica TLS.
    private static Uri LeerUrl(string clave, string defecto)
    {
        string valor = ConfiguracionDeLaAplicacion.Leer(clave, defecto).Trim();
        if (Uri.TryCreate(valor, UriKind.Absolute, out Uri? url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
        {
            return url;
        }

        throw new ConfiguracionInvalidaException(
            $"La variable '{clave}' debe ser una URL absoluta http o https (por ejemplo {defecto})");
    }
}
