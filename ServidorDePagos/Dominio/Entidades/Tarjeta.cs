using System.Globalization;
using System.Text.RegularExpressions;
using ServidorDePagos.Dominio.Excepciones;

namespace ServidorDePagos.Dominio.Entidades;

// Objeto valor con lo único que el sistema guarda de una tarjeta: sus últimos cuatro dígitos.
// El número completo y el código de seguridad se validan y se descartan (no hay medio de pago
// real, SGP2), así una filtración de la base no expone tarjetas.
public sealed partial class Tarjeta
{
    private const int LargoMinimo = 13;
    private const int LargoMaximo = 19;
    private const int DigitosVisibles = 4;
    private const string Mascara = "**** **** **** ";

    public string UltimosDigitos { get; }

    public string Enmascarada => Mascara + UltimosDigitos;

    private Tarjeta(string ultimosDigitos)
    {
        UltimosDigitos = ultimosDigitos;
    }

    // Se acepta el número con espacios o guiones, como se suele escribir en un formulario.
    public static Tarjeta Crear(DatosDeTarjeta datos, DateTime ahoraUtc)
    {
        string numero = NormalizarNumero(datos.Numero);
        ExigirVigencia(datos.Vencimiento, ahoraUtc);
        ExigirCodigoDeSeguridad(datos.CodigoDeSeguridad);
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

    private static string NormalizarNumero(string? numero)
    {
        string limpio = SeparadoresDelNumero().Replace(numero ?? string.Empty, string.Empty);
        if (limpio.Length is < LargoMinimo or > LargoMaximo || !limpio.All(char.IsAsciiDigit))
        {
            throw new DatosInvalidosException(
                $"El número de tarjeta debe tener entre {LargoMinimo} y {LargoMaximo} dígitos");
        }

        return limpio;
    }

    // Una tarjeta MM/AA vale hasta el último día de ese mes inclusive.
    private static void ExigirVigencia(string? vencimiento, DateTime ahoraUtc)
    {
        if (!DateTime.TryParseExact(vencimiento?.Trim(), "MM/yy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime mesDeVencimiento))
        {
            throw new DatosInvalidosException("El vencimiento debe tener el formato MM/AA");
        }

        if (ahoraUtc >= mesDeVencimiento.AddMonths(1))
        {
            throw new DatosInvalidosException("La tarjeta está vencida");
        }
    }

    private static void ExigirCodigoDeSeguridad(string? codigo)
    {
        if (!CodigoDeSeguridadValido().IsMatch(codigo ?? string.Empty))
        {
            throw new DatosInvalidosException("El código de seguridad debe tener 3 o 4 dígitos");
        }
    }

    [GeneratedRegex(@"[\s-]")]
    private static partial Regex SeparadoresDelNumero();

    [GeneratedRegex(@"^[0-9]{3,4}$")]
    private static partial Regex CodigoDeSeguridadValido();

    [GeneratedRegex(@"^[0-9]{4}$")]
    private static partial Regex UltimosDigitosValidos();
}
