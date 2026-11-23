using System.Globalization;
using ClienteAdministrativo.Vistas;

namespace ClienteAdministrativo.Opciones;

// Elegir un modelo por su número en la lista mostrada evita errores de tipeo en el nombre.
internal static class SeleccionDeModelo
{
    // Índice en la lista, o null si se acabó la entrada.
    public static int? Elegir(int cantidad)
    {
        int? numero = LectorDeConsola.Leer<int>($"Número del modelo (1 a {cantidad}):",
            (string texto, out int valor) => ValidarNumero(texto, cantidad, out valor));
        return numero - 1;
    }

    private static string? ValidarNumero(string texto, int cantidad, out int numero)
    {
        bool esNumero = int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out numero);
        return esNumero && numero >= 1 && numero <= cantidad
            ? null
            : $"Ingrese un número entre 1 y {cantidad}.";
    }
}
