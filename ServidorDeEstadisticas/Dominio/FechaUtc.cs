namespace ServidorDeEstadisticas.Dominio;

// Todas las fechas de los eventos viajan en UTC (§7.3). Una sin zona (por ejemplo leída de MySQL)
// se toma como UTC, nunca como hora local del contenedor.
internal static class FechaUtc
{
    public static DateTime Normalizar(DateTime fecha) => fecha.Kind switch
    {
        DateTimeKind.Utc => fecha,
        DateTimeKind.Local => fecha.ToUniversalTime(),
        _ => DateTime.SpecifyKind(fecha, DateTimeKind.Utc)
    };
}
