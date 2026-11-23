using System.Text.RegularExpressions;
using ServidorDePagos.Dominio.Excepciones;

namespace ServidorDePagos.Dominio.Entidades;

// Objeto valor con lo único que el sistema guarda de una tarjeta: sus últimos cuatro dígitos.
// El número completo se valida y se descarta (no hay medio de pago real, SGP2), así una
// filtración de la base no expone tarjetas.
public sealed partial class Tarjeta
{
    private const int DigitosVisibles = 4;
    private const string Mascara = "**** **** **** ";

    public string UltimosDigitos { get; }

    public string Enmascarada => Mascara + UltimosDigitos;

    private Tarjeta(string ultimosDigitos)
    {
        UltimosDigitos = ultimosDigitos;
    }

    // Contrato de la API (§8.2): solo dígitos, entre 13 y 19.
    public static Tarjeta Crear(string? numero)
    {
        if (numero is null || !NumeroValido().IsMatch(numero))
        {
            throw new DatosInvalidosException("La tarjeta debe tener solo dígitos, entre 13 y 19");
        }

        return new Tarjeta(numero[^DigitosVisibles..]);
    }

    // Rehidrata la tarjeta de un pago guardado, que solo tiene sus últimos dígitos.
    internal static Tarjeta Restaurar(string ultimosDigitos)
    {
        if (!UltimosDigitosValidos().IsMatch(ultimosDigitos))
        {
            throw new DominioException("Los últimos dígitos guardados de la tarjeta no son válidos");
        }

        return new Tarjeta(ultimosDigitos);
    }

    public bool TerminaEn(string digitos)
    {
        return UltimosDigitos.EndsWith(digitos, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^[0-9]{13,19}$")]
    private static partial Regex NumeroValido();

    [GeneratedRegex(@"^[0-9]{4}$")]
    private static partial Regex UltimosDigitosValidos();
}
