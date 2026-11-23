namespace ClienteAdministrativo.Vistas;

// Convierte y valida un texto ingresado. Devuelve el motivo del rechazo, o null si es válido.
internal delegate string? Conversion<T>(string texto, out T valor);

// Mismo esqueleto que la consola del Cliente: pedir, convertir, validar y reintentar. Un null en
// la lectura significa siempre lo mismo: se acabó la entrada estándar.
internal static class LectorDeConsola
{
    // Al leer entrada redirigida en UTF-8, .NET mete un carácter invisible al inicio y hay que sacarlo.
    private const char Bom = '﻿';

    public static int? LeerOpcion(int cantidadDeOpciones)
    {
        Consola.Prompt("Ingrese opción: ");
        string? entrada = LeerLinea();
        while (entrada is not null && !EsOpcion(entrada.Trim(), cantidadDeOpciones))
        {
            Consola.Error($"Ingrese un número entre 1 y {cantidadDeOpciones}.");
            Consola.Prompt("Ingrese opción válida: ");
            entrada = LeerLinea();
        }

        return entrada is null ? null : int.Parse(entrada.Trim()) - 1;
    }

    // Obligatorio: un Enter vacío no se acepta y se vuelve a pedir.
    public static T? Leer<T>(string mensaje, Conversion<T> convertir) where T : struct
    {
        Consola.Info(mensaje);
        string? texto = LeerLinea()?.Trim();
        T? valor = null;
        while (texto is not null && (valor = Convertido(texto, convertir)) is null)
        {
            texto = LeerLinea()?.Trim();
        }

        return valor;
    }

    // Opcional: Enter vacío deja el campo sin valor. Se devuelve aparte si se acabó la entrada,
    // porque "sin filtro" y "cancelar todo" son dos desenlaces distintos.
    public static (bool Cancelada, T? Valor) LeerOpcional<T>(string mensaje, Conversion<T> convertir)
        where T : struct
    {
        Consola.Info(mensaje);
        while (LeerLinea()?.Trim() is { } texto)
        {
            if (texto.Length == 0)
                return (false, null);

            if (Convertido(texto, convertir) is T valor)
                return (false, valor);
        }

        return (true, null);
    }

    public static (bool Cancelada, string? Valor) LeerTextoOpcional(
        string mensaje, Func<string, string?> validar)
    {
        Consola.Info(mensaje);
        while (LeerLinea()?.Trim() is { } texto)
        {
            if (texto.Length == 0)
                return (false, null);

            if (EsAceptable(validar(texto)))
                return (false, texto);
        }

        return (true, null);
    }

    public static string? LeerTexto(string mensaje, Func<string, string?> validar)
    {
        Consola.Info(mensaje);
        string? texto = LeerLinea()?.Trim();
        while (texto is not null && !EsAceptable(ErrorDeTexto(texto, validar)))
        {
            texto = LeerLinea()?.Trim();
        }

        return texto;
    }

    private static string? ErrorDeTexto(string texto, Func<string, string?> validar)
        => texto.Length == 0 ? "El texto no puede estar vacío." : validar(texto);

    public static void EsperarEnter()
    {
        Console.WriteLine();
        Consola.Sutil("Presione Enter para continuar...");
        Console.ReadLine();
    }

    private static T? Convertido<T>(string texto, Conversion<T> convertir) where T : struct
        => EsAceptable(convertir(texto, out T valor)) ? valor : null;

    private static bool EsAceptable(string? error)
    {
        if (error is null)
            return true;

        Consola.Error(error);
        return false;
    }

    private static bool EsOpcion(string entrada, int cantidadDeOpciones)
        => int.TryParse(entrada, out int opcion) && opcion >= 1 && opcion <= cantidadDeOpciones;

    // ReadLine devuelve null cuando se acaba la entrada. Eso se toma como salida normal, no como error.
    private static string? LeerLinea() => Console.ReadLine()?.TrimStart(Bom);
}
