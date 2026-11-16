using Common;

namespace Contratos.Webhooks;

// Qué URL de webhook de comprobante se acepta (SC3, §8.4). La manda el usuario al pagar y después
// un servidor le hace un POST: sin estas reglas sería un SSRF (el servidor podría terminar
// llamando a http://mysql:3306 o a http://servidor:5002). La comparten SGP, que la valida al
// registrar el pago, y SC, que la vuelve a validar antes de enviar.
public sealed class PoliticaDeUrlDeWebhook
{
    public const string VariableHostsPermitidos = "COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS";
    public const int LargoMaximo = 500;

    private readonly IReadOnlyCollection<string> _hostsPermitidos;

    // Lista vacía = cualquier host. Con lista, solo esos hosts y sus subdominios.
    public PoliticaDeUrlDeWebhook(IEnumerable<string> hostsPermitidos)
    {
        _hostsPermitidos = hostsPermitidos
            .Select(host => host.Trim().TrimEnd('.').ToLowerInvariant())
            .Where(host => host.Length > 0)
            .ToList();
    }

    public static PoliticaDeUrlDeWebhook Cargar()
    {
        string lista = ConfiguracionDeLaAplicacion.Leer(VariableHostsPermitidos, string.Empty);
        return new PoliticaDeUrlDeWebhook(lista.Split(','));
    }

    // Patrón TryX: no es un error de programación que la URL no cumpla, así que no lanza; quien
    // llama decide (SGP responde 400, SC no envía).
    public bool EsAdmisible(string url, out string motivo)
    {
        motivo = Rechazo(url);
        return motivo.Length == 0;
    }

    private string Rechazo(string url)
    {
        if (url.Length > LargoMaximo)
        {
            return $"La URL de webhook no puede superar los {LargoMaximo} caracteres";
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? direccion)
            || (direccion.Scheme != Uri.UriSchemeHttp && direccion.Scheme != Uri.UriSchemeHttps))
        {
            return "La URL de webhook debe ser absoluta y http o https";
        }

        if (direccion.UserInfo.Length > 0)
        {
            return "La URL de webhook no puede llevar usuario ni clave";
        }

        return EsHostPermitido(direccion.IdnHost)
            ? string.Empty
            : $"El host '{direccion.Host}' no está en la lista de webhooks permitidos";
    }

    private bool EsHostPermitido(string host)
    {
        string normalizado = host.TrimEnd('.').ToLowerInvariant();
        return _hostsPermitidos.Count == 0 || _hostsPermitidos.Any(permitido =>
            normalizado == permitido || normalizado.EndsWith("." + permitido, StringComparison.Ordinal));
    }
}
