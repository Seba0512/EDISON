namespace ServidorDeEstadisticas.Dominio;

// Lado de lectura de las estadísticas (SEC2, CA1, CA2). Separado de IAlmacenDeEstadisticas (ISP):
// quien consulta no necesita abrir unidades de trabajo ni registrar eventos.
internal interface IConsultasDeEstadisticas
{
    // Las cifras de un modelo; en cero si todavía no tuvo movimientos.
    Task<DatosDeEstadistica> ObtenerAsync(string modelo, CancellationToken token);

    // Modelos con estadísticas que siguen en el catálogo, para que el cliente administrativo elija.
    Task<IReadOnlyList<string>> ListarModelosAsync(CancellationToken token);

    Task<ResumenGeneral> ObtenerGeneralesAsync(FiltroDeGenerales filtro, CancellationToken token);
}

// CA2: todos los filtros son opcionales. Desde incluido, hasta excluido, texto contenido en el
// nombre del modelo y largo del ranking. Se valida al crearlo, antes de consultar.
internal sealed class FiltroDeGenerales
{
    public const int TopPorDefecto = 5;
    public const int TopMaximo = 100;
    private const int LargoMaximoTexto = 60;

    private FiltroDeGenerales(DateTime? desde, DateTime? hasta, string? texto, int top)
    {
        Desde = desde;
        Hasta = hasta;
        Texto = texto;
        Top = top;
    }

    public DateTime? Desde { get; }
    public DateTime? Hasta { get; }
    public string? Texto { get; }
    public int Top { get; }

    public static FiltroDeGenerales SinFiltros() => new(null, null, null, TopPorDefecto);

    public static FiltroDeGenerales Crear(DateTime? desde, DateTime? hasta, string? texto, int? top)
    {
        DateTime? desdeUtc = desde.HasValue ? FechaUtc.Normalizar(desde.Value) : null;
        DateTime? hastaUtc = hasta.HasValue ? FechaUtc.Normalizar(hasta.Value) : null;
        if (desdeUtc >= hastaUtc)
        {
            throw new EstadisticaInvalidaException("La fecha 'desde' debe ser anterior a 'hasta'");
        }

        return new FiltroDeGenerales(desdeUtc, hastaUtc, TextoValidado(texto), TopValidado(top));
    }

    private static string? TextoValidado(string? texto)
    {
        string limpio = texto?.Trim() ?? string.Empty;
        if (limpio.Length > LargoMaximoTexto)
        {
            throw new EstadisticaInvalidaException(
                $"El texto del modelo no puede superar los {LargoMaximoTexto} caracteres");
        }

        return limpio.Length == 0 ? null : limpio;
    }

    private static int TopValidado(int? top)
    {
        int largo = top ?? TopPorDefecto;
        if (largo is < 1 or > TopMaximo)
        {
            throw new EstadisticaInvalidaException($"El ranking debe tener entre 1 y {TopMaximo} puestos");
        }

        return largo;
    }
}

// SEC2: total de ventas, facturación y ranking del conjunto filtrado. Los totales cubren todo el
// conjunto; el ranking, solo los primeros puestos.
internal sealed record ResumenGeneral(int TotalVentas, decimal Facturacion, IReadOnlyList<PuestoDeRanking> Ranking);

internal sealed record PuestoDeRanking(int Puesto, string Modelo, int Ventas, decimal Facturado);
