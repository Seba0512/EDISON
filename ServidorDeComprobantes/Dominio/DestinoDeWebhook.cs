namespace ServidorDeComprobantes.Dominio;

// Regla anti-SSRF de SC3 (§8.4, trampa 22): la URL del webhook la elige el usuario al pagar, así
// que sin esta validación el servidor podría terminar haciendo POST a servicios internos de la red
// de Docker (mysql, servidor, rabbitmq). Solo se aceptan URL absolutas http o https, de hasta 500
// caracteres y, si hay lista blanca, hacia uno de sus hosts.
internal sealed class DestinoDeWebhook
{
    public const int LargoMaximo = 500;

    private readonly IReadOnlySet<string> _hostsPermitidos;

    // Lista vacía: cualquier host (lo que dice el contrato cuando la variable no está definida).
    public DestinoDeWebhook(IEnumerable<string> hostsPermitidos)
    {
        _hostsPermitidos = hostsPermitidos
            .Select(host => host.Trim())
            .Where(host => host.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public bool TieneListaBlanca => _hostsPermitidos.Count > 0;

    // Devuelve el motivo del rechazo, o null si la URL se puede usar.
    public string? Validar(string url, out Uri? destino)
    {
        destino = null;
        if (url.Length > LargoMaximo)
            return $"la URL supera los {LargoMaximo} caracteres";

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? candidata))
            return "la URL no es absoluta";

        string? motivo = MotivoDeRechazo(candidata);
        destino = motivo is null ? candidata : null;
        return motivo;
    }

    // Las credenciales dentro de la URL (usuario:clave@host) quedarían en los logs: se rechazan.
    private string? MotivoDeRechazo(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            return $"el esquema '{url.Scheme}' no es http ni https";

        if (url.UserInfo.Length > 0)
            return "la URL no puede llevar credenciales";

        return TieneListaBlanca && !_hostsPermitidos.Contains(url.Host)
            ? $"el host '{url.Host}' no está en COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS"
            : null;
    }
}
