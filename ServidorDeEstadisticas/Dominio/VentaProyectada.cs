namespace ServidorDeEstadisticas.Dominio;

// Una venta acreditada tal como la necesitan las estadísticas generales (CA2): modelo, importe y
// fecha, para filtrar por período y por texto. Se valida al crearla, antes de tocar la base.
internal sealed class VentaProyectada
{
    private VentaProyectada(Guid idVenta, string modelo, decimal importe, DateTime fecha)
    {
        IdVenta = idVenta;
        Modelo = modelo;
        Importe = importe;
        Fecha = fecha;
    }

    public Guid IdVenta { get; }
    public string Modelo { get; }
    public decimal Importe { get; }
    public DateTime Fecha { get; }

    public static VentaProyectada Crear(Guid idVenta, string? modelo, decimal importe, DateTime fecha)
    {
        if (idVenta == Guid.Empty)
        {
            throw new EstadisticaInvalidaException("La venta no trae su id");
        }

        if (importe < 0)
        {
            throw new EstadisticaInvalidaException("El importe de una venta no puede ser negativo");
        }

        return new VentaProyectada(idVenta, EstadisticaDeModelo.NombreValidado(modelo), importe,
            FechaUtc.Normalizar(fecha));
    }
}
