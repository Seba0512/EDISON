using System.Globalization;

namespace ClienteAdministrativo.Vistas;

// Conversiones de la consola con las mismas reglas que aplican los servidores, para avisar campo
// a campo en vez de esperar el rechazo remoto. Los servidores siguen siendo la autoridad final.
internal static class Formatos
{
    public const string FormatoDeFecha = "dd-MM-yyyy";
    public const int TopMaximo = 100;
    public const int LargoMaximoDeTexto = 60;
    public const long PrecioMaximo = 9_999_999_999;

    public static string? Fecha(string texto, out DateOnly fecha)
        => DateOnly.TryParseExact(texto, FormatoDeFecha, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out fecha)
            ? null
            : $"'{texto}' no es una fecha válida: use el formato {FormatoDeFecha}.";

    // Mismo rango que acepta el servidor de estadísticas para el largo del ranking.
    public static string? Top(string texto, out int top)
    {
        if (!int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out top))
            return $"'{texto}' no es un número entero positivo.";

        return top is < 1 or > TopMaximo ? $"El top debe estar entre 1 y {TopMaximo}." : null;
    }

    // Los precios viajan como int64 porque el dominio redondea a unidades enteras (§6).
    public static string? Precio(string texto, out long precio)
    {
        if (!long.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out precio))
            return $"'{texto}' no es un precio válido: use un número entero, sin separadores.";

        return precio is < 1 or > PrecioMaximo
            ? $"El precio debe estar entre 1 y {PrecioMaximo}."
            : null;
    }

    public static string? TextoDeModelo(string texto)
        => texto.Length > LargoMaximoDeTexto
            ? $"El texto no puede superar los {LargoMaximoDeTexto} caracteres."
            : null;

    // Sin separador de miles, como en el Cliente: con coma o punto, 52.000 sería ambiguo.
    public static string Importe(long importe) => importe.ToString(CultureInfo.InvariantCulture);
}
