namespace ServidorDeEstadisticas.Dominio;

// Cifras comerciales de un modelo (SEC1). Es el experto en sus propias cifras: cada evento se
// traduce en una operación de esta clase y nadie más modifica los contadores.
// Supuestos (documentados): las confirmaciones son históricas y una cancelación posterior no las
// resta, se cuenta aparte; solo una venta acreditada factura; una baja conserva la historia.
internal sealed class EstadisticaDeModelo
{
    private const int LargoMaximoModelo = 60;

    private EstadisticaDeModelo(DatosDeEstadistica datos)
    {
        Modelo = datos.Modelo;
        ReservasConfirmadas = datos.ReservasConfirmadas;
        ReservasCanceladas = datos.ReservasCanceladas;
        Ventas = datos.Ventas;
        Facturado = datos.Facturado;
        Eliminado = datos.Eliminado;
        Actualizada = datos.Actualizada;
    }

    public string Modelo { get; }
    public int ReservasConfirmadas { get; private set; }
    public int ReservasCanceladas { get; private set; }
    public int Ventas { get; private set; }
    public decimal Facturado { get; private set; }
    public bool Eliminado { get; private set; }
    public DateTime Actualizada { get; private set; }

    public static EstadisticaDeModelo Nueva(string? modelo)
    {
        return new EstadisticaDeModelo(new DatosDeEstadistica(
            NombreValidado(modelo), 0, 0, 0, 0m, false, DateTime.MinValue));
    }

    public static EstadisticaDeModelo Restaurar(DatosDeEstadistica datos) => new(datos);

    public static string NombreValidado(string? modelo)
    {
        string nombre = modelo?.Trim() ?? string.Empty;
        if (nombre.Length is 0 or > LargoMaximoModelo)
        {
            throw new EstadisticaInvalidaException(
                $"El nombre del modelo debe tener entre 1 y {LargoMaximoModelo} caracteres");
        }

        return nombre;
    }

    public void AplicarConfirmacion(DateTime fecha)
    {
        ReservasConfirmadas++;
        Tocar(fecha);
    }

    public void AplicarCancelacion(DateTime fecha)
    {
        ReservasCanceladas++;
        Tocar(fecha);
    }

    public void AplicarVenta(VentaProyectada venta)
    {
        Ventas++;
        Facturado += venta.Importe;
        Tocar(venta.Fecha);
    }

    // Un alta o modificación posterior a la baja vuelve a mostrar el modelo (se creó de nuevo con
    // el mismo nombre). Una modificación vieja que llega tarde no lo revive.
    public void RegistrarActualizacion(DateTime fecha)
    {
        if (fecha >= Actualizada)
        {
            Eliminado = false;
        }

        Tocar(fecha);
    }

    public void RegistrarBaja(DateTime fecha)
    {
        Eliminado = true;
        Tocar(fecha);
    }

    public DatosDeEstadistica TomarDatos() => new(Modelo, ReservasConfirmadas, ReservasCanceladas,
        Ventas, Facturado, Eliminado, Actualizada);

    // Los eventos pueden llegar desordenados (reentregas): la fecha nunca retrocede.
    private void Tocar(DateTime fecha)
    {
        DateTime fechaUtc = FechaUtc.Normalizar(fecha);
        if (fechaUtc > Actualizada)
        {
            Actualizada = fechaUtc;
        }
    }
}

// Foto de las cifras para persistirlas o exponerlas, sin comportamiento.
internal sealed record DatosDeEstadistica(string Modelo, int ReservasConfirmadas,
    int ReservasCanceladas, int Ventas, decimal Facturado, bool Eliminado, DateTime Actualizada);

internal sealed class EstadisticaInvalidaException : Exception
{
    public EstadisticaInvalidaException(string mensaje) : base(mensaje)
    {
    }
}
