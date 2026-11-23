namespace ClienteAdministrativo.Vistas;

// Copia del estilo de consola de Cliente (colores y tablas), para que las dos consolas se vean
// iguales. Se duplica a propósito: Cliente es un ejecutable y moverlo a Common tocaría el cliente
// del OB1/OB2 solo por estética.
//
// Centraliza el estilo de la consola (colores, encabezados, separadores) para no repetir
// el manejo de ForegroundColor en cada punto donde se imprime algo.
internal static class Consola
{
    public static void Titulo(string texto)
    {
        Console.WriteLine();
        ConColor(ConsoleColor.Cyan, () => Console.WriteLine(texto));
        Separador();
    }

    public static void Exito(string mensaje)
        => ConColor(ConsoleColor.Green, () => Console.WriteLine(mensaje));

    public static void Error(string mensaje)
        => ConColor(ConsoleColor.Red, () => Console.WriteLine(mensaje));

    // Variante para los errores fatales que ya se escribían por stderr. Mantiene ese flujo
    // y solo agrega color.
    public static void ErrorFatal(string mensaje)
        => ConColor(ConsoleColor.Red, () => Console.Error.WriteLine(mensaje));

    public static void Info(string mensaje)
        => ConColor(ConsoleColor.Cyan, () => Console.WriteLine(mensaje));

    public static void Sutil(string mensaje)
        => ConColor(ConsoleColor.DarkGray, () => Console.WriteLine(mensaje));

    public static void Prompt(string mensaje)
        => ConColor(ConsoleColor.Cyan, () => Console.Write(mensaje));

    public static void Campo(string etiqueta, string valor)
    {
        ConColor(ConsoleColor.DarkCyan, () => Console.Write($"{etiqueta}: "));
        Console.WriteLine(valor);
    }

    public static void Separador(int ancho = 60)
        => ConColor(ConsoleColor.DarkGray, () => Console.WriteLine(new string('─', ancho)));

    public static void ConColor(ConsoleColor color, Action accion)
    {
        ConsoleColor original = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = color;
            accion();
        }
        finally
        {
            Console.ForegroundColor = original;
        }
    }
}

// Dibuja tablas con bordes a partir de encabezados y filas ya formateadas como texto.
// El ancho de cada columna se calcula con el contenido más largo para no truncar nunca.
internal static class TablaDeConsola
{
    private static readonly BordeDeTabla BordeSuperior = new('┌', '┬', '┐');
    private static readonly BordeDeTabla BordeIntermedio = new('├', '┼', '┤');
    private static readonly BordeDeTabla BordeInferior = new('└', '┴', '┘');

    public static void Mostrar(
        IReadOnlyList<string> encabezados,
        IReadOnlyList<string[]> filas,
        IReadOnlyList<bool>? alinearADerecha = null)
    {
        int[] anchos = CalcularAnchos(encabezados, filas);
        Alineacion alineacion = new(alinearADerecha, encabezados.Count);

        EscribirBorde(anchos, BordeSuperior);
        EscribirFila(encabezados, anchos, alineacion, ConsoleColor.White);
        EscribirBorde(anchos, BordeIntermedio);
        foreach (string[] fila in filas)
            EscribirFila(fila, anchos, alineacion, Console.ForegroundColor);
        EscribirBorde(anchos, BordeInferior);
    }

    private static int[] CalcularAnchos(
        IReadOnlyList<string> encabezados, IReadOnlyList<string[]> filas)
    {
        int[] anchos = encabezados.Select(encabezado => encabezado.Length).ToArray();
        foreach (string[] fila in filas)
            for (int columna = 0; columna < anchos.Length; columna++)
                anchos[columna] = Math.Max(anchos[columna], fila[columna].Length);

        return anchos;
    }

    private static void EscribirFila(
        IReadOnlyList<string> celdas, int[] anchos, Alineacion alineacion, ConsoleColor color)
    {
        EscribirSeparadorVertical();
        for (int columna = 0; columna < celdas.Count; columna++)
        {
            string celda = alineacion.Encuadrar(celdas[columna], anchos[columna], columna);
            Console.Write(' ');
            Consola.ConColor(color, () => Console.Write(celda));
            Console.Write(' ');
            EscribirSeparadorVertical();
        }

        Console.WriteLine();
    }

    private static void EscribirBorde(int[] anchos, BordeDeTabla borde)
    {
        Consola.ConColor(ConsoleColor.DarkGray, () =>
        {
            Console.Write(borde.Inicio);
            for (int columna = 0; columna < anchos.Length; columna++)
            {
                Console.Write(new string('─', anchos[columna] + 2));
                Console.Write(columna < anchos.Length - 1 ? borde.Medio : borde.Fin);
            }

            Console.WriteLine();
        });
    }

    private static void EscribirSeparadorVertical()
        => Consola.ConColor(ConsoleColor.DarkGray, () => Console.Write('│'));

    private readonly record struct BordeDeTabla(char Inicio, char Medio, char Fin);

    private readonly struct Alineacion
    {
        private readonly bool[] _aLaDerecha;

        public Alineacion(IReadOnlyList<bool>? aLaDerecha, int columnas)
        {
            _aLaDerecha = new bool[columnas];
            if (aLaDerecha is null)
                return;

            for (int columna = 0; columna < columnas; columna++)
                _aLaDerecha[columna] = aLaDerecha[columna];
        }

        public string Encuadrar(string celda, int ancho, int columna)
            => _aLaDerecha[columna] ? celda.PadLeft(ancho) : celda.PadRight(ancho);
    }
}
