using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// Registro y resolución de un pago con la regla de aprobación simulada (SGP1, SGP2).
internal static class PagoTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("P01 un pago nuevo queda pendiente con el importe de la reserva", PagoNuevo);
        yield return new("P02 registrar exige ids, comprador e importe válidos", RegistroInvalido);
        yield return new("P03 tarjeta común se acredita", TarjetaComunSeAcredita);
        yield return new("P04 tarjeta terminada en 0000 se rechaza con motivo", TerminadaEnCerosSeRechaza);
        yield return new("P05 un pago se resuelve una sola vez", ResolucionUnica);
        yield return new("P06 solo el comprador es dueño del pago", DuenoDelPago);
        yield return new("P07 restaurar conserva el estado guardado", RestaurarConservaEstado);
    }

    public static Pago Nuevo(string numeroDeTarjeta = "4111 1111 1111 1111", string comprador = "juan")
    {
        return Pago.Registrar(Guid.NewGuid(), new ReservaAPagar(Guid.NewGuid(), comprador, 1500.50m),
            TarjetaTests.Valida(numeroDeTarjeta));
    }

    private static Task PagoNuevo()
    {
        Pago pago = Nuevo(comprador: "  juan ");
        Exigir(pago.EstaPendiente && pago.Importe == 1500.50m, "Nace pendiente con el importe reservado");
        Exigir(pago.Comprador == "juan" && pago.FechaDeResolucion is null && pago.MotivoDeRechazo is null,
            "Sin resolución ni motivo y con el comprador recortado");
        Exigir(pago.FechaDeRegistro.Kind == DateTimeKind.Utc, "La fecha de registro está en UTC");
        return Task.CompletedTask;
    }

    private static async Task RegistroInvalido()
    {
        Tarjeta tarjeta = TarjetaTests.Valida();
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.Empty, new ReservaAPagar(Guid.NewGuid(), "juan", 10), tarjeta));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), new ReservaAPagar(Guid.Empty, "juan", 10), tarjeta));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), new ReservaAPagar(Guid.NewGuid(), " ", 10), tarjeta));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), new ReservaAPagar(Guid.NewGuid(), "juan", 0), tarjeta));
    }

    private static Task TarjetaComunSeAcredita()
    {
        Pago pago = Nuevo();
        pago.Resolver(new AprobacionPorTarjeta());
        Exigir(pago.Estado == EstadoDePago.Acreditado, "Debe acreditarse");
        Exigir(pago.MotivoDeRechazo is null && pago.FechaDeResolucion is not null,
            "Acreditado sin motivo y con fecha de resolución");
        return Task.CompletedTask;
    }

    private static Task TerminadaEnCerosSeRechaza()
    {
        Pago pago = Nuevo("4111 1111 1111 0000");
        pago.Resolver(new AprobacionPorTarjeta());
        Exigir(pago.Estado == EstadoDePago.Rechazado, "Debe rechazarse");
        Exigir(!string.IsNullOrWhiteSpace(pago.MotivoDeRechazo), "El rechazo informa su motivo");
        return Task.CompletedTask;
    }

    private static async Task ResolucionUnica()
    {
        Pago pago = Nuevo();
        pago.Resolver(new AprobacionPorTarjeta());
        await Excepcion<DominioException>(() => pago.Resolver(new AprobacionPorTarjeta()));
        Exigir(pago.Estado == EstadoDePago.Acreditado, "El primer resultado se mantiene");
    }

    private static Task DuenoDelPago()
    {
        Pago pago = Nuevo(comprador: "Juan");
        Exigir(pago.FueHechoPor("juan") && pago.FueHechoPor(" JUAN "), "Sin distinguir mayúsculas");
        Exigir(!pago.FueHechoPor("andres"), "Otro usuario no es el dueño");
        return Task.CompletedTask;
    }

    private static Task RestaurarConservaEstado()
    {
        Pago original = Nuevo("4111 1111 1111 0000");
        original.Resolver(new AprobacionPorTarjeta());
        LecturaDePago guardado = original.TomarLectura() with
        {
            FechaDeRegistro = DateTime.SpecifyKind(original.FechaDeRegistro, DateTimeKind.Unspecified)
        };
        Pago restaurado = Pago.Restaurar(guardado);
        Exigir(restaurado.TomarLectura() == original.TomarLectura(), "La lectura debe ser idéntica");
        Exigir(restaurado.FechaDeRegistro.Kind == DateTimeKind.Utc, "Las fechas vuelven en UTC");
        return Task.CompletedTask;
    }
}
