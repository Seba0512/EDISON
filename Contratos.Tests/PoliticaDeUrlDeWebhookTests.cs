using Contratos.Webhooks;
using static Contratos.Tests.Verificaciones;

namespace Contratos.Tests;

// URL de webhook del comprobante (SC3, §8.4): la valida SGP al registrar el pago y SC antes de
// enviar. Son los casos del plan de pruebas de la defensa (ftp://, host fuera de la lista, mysql).
internal static class PoliticaDeUrlDeWebhookTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("U01 sin lista se acepta cualquier URL http o https", SinLista);
        yield return new("U02 esquema, URL relativa, largo y credenciales se rechazan", FormatoInvalido);
        yield return new("U03 con lista solo esos hosts y sus subdominios", ConLista);
    }

    private static Task SinLista()
    {
        PoliticaDeUrlDeWebhook politica = new(Array.Empty<string>());
        Exigir(Admite(politica, "https://webhook.site/abc") && Admite(politica, "http://web:8080/api/webhooks/prueba"),
            "Sin lista se acepta cualquier host http o https");
        return Task.CompletedTask;
    }

    private static Task FormatoInvalido()
    {
        PoliticaDeUrlDeWebhook politica = new(Array.Empty<string>());
        string[] invalidas =
        {
            "ftp://webhook.site/abc", "file:///etc/passwd", "/api/webhooks/prueba", "webhook.site/abc",
            "https://usuario:clave@webhook.site/abc", "https://webhook.site/" + new string('a', 500)
        };
        foreach (string url in invalidas)
        {
            Exigir(!politica.EsAdmisible(url, out string motivo) && motivo.Length > 0,
                $"Debía rechazar {url[..Math.Min(url.Length, 40)]} con un motivo");
        }

        return Task.CompletedTask;
    }

    private static Task ConLista()
    {
        PoliticaDeUrlDeWebhook politica = new(new[] { " Discord.com ", "webhook.site", "" });
        Exigir(Admite(politica, "https://discord.com/api/webhooks/1") && Admite(politica, "https://ptb.discord.com/x")
            && Admite(politica, "https://WEBHOOK.site/abc"), "Acepta los hosts de la lista y sus subdominios");
        Exigir(!Admite(politica, "http://mysql:3306") && !Admite(politica, "http://servidor:5002/webhooks/pagos")
            && !Admite(politica, "https://discord.com.atacante.io/x") && !Admite(politica, "https://nodiscord.com/x"),
            "Rechaza hosts internos y los que solo se parecen a los permitidos");
        return Task.CompletedTask;
    }

    private static bool Admite(PoliticaDeUrlDeWebhook politica, string url)
    {
        return politica.EsAdmisible(url, out _);
    }
}
