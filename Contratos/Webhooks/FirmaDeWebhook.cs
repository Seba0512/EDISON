using System.Security.Cryptography;
using System.Text;

namespace Contratos.Webhooks;

// Firma HMAC-SHA256 del webhook de pagos (§8.3): SGP firma el cuerpo crudo con el secreto
// compartido y SP lo verifica antes de deserializar. Una sola clase para las dos puntas garantiza
// que el formato de la cabecera ("sha256=<hex>") sea el mismo.
public sealed class FirmaDeWebhook
{
    public const string CabeceraFirma = "X-Edison-Firma";
    public const string CabeceraEvento = "X-Edison-Evento";
    public const string CabeceraEntrega = "X-Edison-Entrega";
    public const string EventoPagoAcreditado = "pago.acreditado";

    private const string Prefijo = "sha256=";
    private const int BytesMinimosDelSecreto = 16;

    private readonly byte[] _clave;

    public FirmaDeWebhook(string secreto)
    {
        if (string.IsNullOrWhiteSpace(secreto)
            || Encoding.UTF8.GetByteCount(secreto) < BytesMinimosDelSecreto)
        {
            throw new ArgumentException(
                $"El secreto del webhook debe tener al menos {BytesMinimosDelSecreto} caracteres",
                nameof(secreto));
        }

        _clave = Encoding.UTF8.GetBytes(secreto);
    }

    public string Firmar(ReadOnlySpan<byte> cuerpo)
        => Prefijo + Convert.ToHexString(HMACSHA256.HashData(_clave, cuerpo)).ToLowerInvariant();

    // Comparación en tiempo constante: no revela cuántos caracteres coinciden (ataque de tiempo).
    public bool EsValida(ReadOnlySpan<byte> cuerpo, string? firmaRecibida)
    {
        if (string.IsNullOrEmpty(firmaRecibida))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Firmar(cuerpo)), Encoding.ASCII.GetBytes(firmaRecibida));
    }
}
