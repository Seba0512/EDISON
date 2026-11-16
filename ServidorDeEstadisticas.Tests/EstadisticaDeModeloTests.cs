using ServidorDeEstadisticas.Dominio;
using static ServidorDeEstadisticas.Tests.Verificaciones;

namespace ServidorDeEstadisticas.Tests;

// Reglas de las cifras de un modelo (SEC1) y los supuestos documentados.
internal static class EstadisticaDeModeloTests
{
    private static readonly DateTime Lunes = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("D01 confirmaciones históricas: cancelar no las resta, se cuenta aparte", ConfirmarYCancelar);
        yield return new("D02 cada venta suma una venta y su importe", Ventas);
        yield return new("D03 la baja conserva la historia y un alta posterior lo revive", BajaYAlta);
        yield return new("D04 una modificación vieja no revive un modelo dado de baja", ModificacionTardia);
        yield return new("D05 la fecha de actualización nunca retrocede", FechaMonotona);
        yield return new("D06 nombre de modelo vacío o largo y venta inválida se rechazan", Invalidos);
    }

    private static Task ConfirmarYCancelar()
    {
        EstadisticaDeModelo estadistica = EstadisticaDeModelo.Nueva("  Model Y ");
        estadistica.AplicarConfirmacion(Lunes);
        estadistica.AplicarConfirmacion(Lunes);
        estadistica.AplicarCancelacion(Lunes);
        Exigir(estadistica.Modelo == "Model Y", "El nombre se guarda sin espacios sobrantes");
        Exigir(estadistica.ReservasConfirmadas == 2, "Las confirmaciones son históricas");
        Exigir(estadistica.ReservasCanceladas == 1, "Las cancelaciones se cuentan aparte");
        Exigir(estadistica.Ventas == 0 && estadistica.Facturado == 0, "Confirmar no factura");
        return Task.CompletedTask;
    }

    private static Task Ventas()
    {
        EstadisticaDeModelo estadistica = EstadisticaDeModelo.Nueva("Model 3");
        estadistica.AplicarVenta(VentaProyectada.Crear(Guid.NewGuid(), "Model 3", 45000m, Lunes));
        estadistica.AplicarVenta(VentaProyectada.Crear(Guid.NewGuid(), "Model 3", 47000.50m, Lunes));
        Exigir(estadistica.Ventas == 2, "Cuenta las dos ventas");
        Exigir(estadistica.Facturado == 92000.50m, "Suma los importes");
        return Task.CompletedTask;
    }

    private static Task BajaYAlta()
    {
        EstadisticaDeModelo estadistica = EstadisticaDeModelo.Nueva("Model S");
        estadistica.AplicarConfirmacion(Lunes);
        estadistica.RegistrarBaja(Lunes.AddHours(1));
        Exigir(estadistica.Eliminado && estadistica.ReservasConfirmadas == 1, "La baja conserva las cifras");
        estadistica.RegistrarActualizacion(Lunes.AddHours(2));
        Exigir(!estadistica.Eliminado, "Un alta posterior vuelve a mostrar el modelo");
        return Task.CompletedTask;
    }

    private static Task ModificacionTardia()
    {
        EstadisticaDeModelo estadistica = EstadisticaDeModelo.Nueva("Model X");
        estadistica.RegistrarBaja(Lunes.AddHours(1));
        estadistica.RegistrarActualizacion(Lunes);
        Exigir(estadistica.Eliminado, "Una modificación anterior a la baja no lo revive");
        return Task.CompletedTask;
    }

    private static Task FechaMonotona()
    {
        EstadisticaDeModelo estadistica = EstadisticaDeModelo.Nueva("Model Y");
        estadistica.AplicarConfirmacion(Lunes.AddHours(3));
        estadistica.AplicarCancelacion(Lunes);
        Exigir(estadistica.Actualizada == Lunes.AddHours(3), "Un evento atrasado no retrocede la fecha");
        estadistica.AplicarConfirmacion(DateTime.SpecifyKind(Lunes.AddHours(4), DateTimeKind.Unspecified));
        Exigir(estadistica.Actualizada == Lunes.AddHours(4) && estadistica.Actualizada.Kind == DateTimeKind.Utc,
            "Una fecha sin zona se toma como UTC");
        return Task.CompletedTask;
    }

    private static Task Invalidos()
    {
        Excepcion<EstadisticaInvalidaException>(() => EstadisticaDeModelo.Nueva(null));
        Excepcion<EstadisticaInvalidaException>(() => EstadisticaDeModelo.Nueva("   "));
        Excepcion<EstadisticaInvalidaException>(() => EstadisticaDeModelo.Nueva(new string('x', 61)));
        Excepcion<EstadisticaInvalidaException>(() => VentaProyectada.Crear(Guid.NewGuid(), "M", -1m, Lunes));
        Excepcion<EstadisticaInvalidaException>(() => VentaProyectada.Crear(Guid.Empty, "M", 1m, Lunes));
        return Task.CompletedTask;
    }
}
