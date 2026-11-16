using System.Security.Cryptography;
using System.Text;
using Contratos.Webhooks;
using static Contratos.Tests.Verificaciones;

namespace Contratos.Tests;

// La firma del webhook de pagos (§8.3) la calcula SGP y la verifica SP con la misma clase.
internal static class FirmaDeWebhookTests
{
    private const string Secreto = "secreto_de_prueba_largo";
    private static readonly byte[] Cuerpo =
        Encoding.UTF8.GetBytes("{\"idPago\":\"1\",\"importe\":52000}");

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("F01 la firma es HMAC-SHA256 del cuerpo crudo con prefijo sha256=",
            FormatoEstandar);
        yield return new("F02 la firma propia se acepta", FirmaPropiaValida);
        yield return new("F03 cuerpo alterado, otro secreto o sin firma se rechazan", FirmasInvalidas);
        yield return new("F04 un secreto vacío o corto no se acepta", SecretoCorto);
    }

    private static Task FormatoEstandar()
    {
        string esperada = "sha256=" + Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secreto), Cuerpo)).ToLowerInvariant();
        Exigir(new FirmaDeWebhook(Secreto).Firmar(Cuerpo) == esperada,
            "La firma debe ser verificable por cualquier implementación estándar de HMAC");
        return Task.CompletedTask;
    }

    private static Task FirmaPropiaValida()
    {
        FirmaDeWebhook firma = new(Secreto);
        Exigir(firma.EsValida(Cuerpo, firma.Firmar(Cuerpo)), "La firma propia debe validar");
        return Task.CompletedTask;
    }

    private static Task FirmasInvalidas()
    {
        FirmaDeWebhook firma = new(Secreto);
        string valida = firma.Firmar(Cuerpo);
        byte[] alterado = Encoding.UTF8.GetBytes("{\"idPago\":\"1\",\"importe\":1}");
        string otroSecreto = new FirmaDeWebhook("otro_secreto_largo_distinto").Firmar(Cuerpo);
        Exigir(!firma.EsValida(alterado, valida), "Un cuerpo alterado no debe validar");
        Exigir(!firma.EsValida(Cuerpo, otroSecreto), "Una firma con otro secreto no debe validar");
        Exigir(!firma.EsValida(Cuerpo, null), "Sin firma no debe validar");
        Exigir(!firma.EsValida(Cuerpo, valida.ToUpperInvariant()), "La firma no admite variantes");
        Exigir(!firma.EsValida(Cuerpo, valida[..^1]), "Una firma truncada no debe validar");
        return Task.CompletedTask;
    }

    private static Task SecretoCorto()
    {
        Excepcion<ArgumentException>(() => _ = new FirmaDeWebhook(""));
        Excepcion<ArgumentException>(() => _ = new FirmaDeWebhook("corto"));
        return Task.CompletedTask;
    }
}
