using System.Text;
using Common;
using Contratos.Mensajeria;
using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas;

// Todo lo que depende del entorno llega por variables de entorno (§11.3) y se valida al arrancar.
// Los valores por defecto apuntan a localhost para correrlo fuera de Docker; los secretos no tienen.
internal sealed class ConfiguracionServidorWebDeVentas
{
    private const string UrlPrincipalPorDefecto = "http://localhost:5001";
    private const string UrlPagosPorDefecto = "http://localhost:8082";
    private const int BytesMinimosDeLaClaveJwt = 32;
    private const int MinutosMaximosDelToken = 24 * 60;

    public Uri UrlPrincipalGrpc { get; private init; } = null!;
    public Uri UrlPagos { get; private init; } = null!;
    public OpcionesJwt Jwt { get; private init; } = null!;
    public OpcionesRabbit Rabbit { get; private init; } = null!;

    public static ConfiguracionServidorWebDeVentas Cargar()
    {
        return new ConfiguracionServidorWebDeVentas
        {
            UrlPrincipalGrpc = LeerUrl("PRINCIPAL_GRPC_URL", UrlPrincipalPorDefecto),
            UrlPagos = LeerUrl("PAGOS_URL", UrlPagosPorDefecto),
            Jwt = new OpcionesJwt(
                LeerClaveJwt(),
                ConfiguracionDeLaAplicacion.Leer("JWT_EMISOR", "edison"),
                ConfiguracionDeLaAplicacion.Leer("JWT_AUDIENCIA", "edison-web"),
                LeerDuracionDelToken()),
            Rabbit = OpcionesRabbit.Cargar()
        };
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

    // HS256 necesita una clave de al menos 256 bits. El servidor de pagos valida con la misma.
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

    // Stateless: un token no se puede revocar, así que dura poco (60 minutos por defecto).
    private static TimeSpan LeerDuracionDelToken()
    {
        int minutos = ConfiguracionDeLaAplicacion.LeerEntero("JWT_MINUTOS", 60);
        if (minutos is < 1 or > MinutosMaximosDelToken)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'JWT_MINUTOS' debe estar entre 1 y {MinutosMaximosDelToken}");
        }

        return TimeSpan.FromMinutes(minutos);
    }
}
