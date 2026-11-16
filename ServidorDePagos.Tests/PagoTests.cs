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
        yield return new("P01 un pago nuevo queda pendiente con lo que confirmó SP", PagoNuevo);
        yield return new("P02 registrar exige ids, usuario, modelo e importe válidos", RegistroInvalido);
        yield return new("P03 tarjeta común se acredita", TarjetaComunSeAcredita);
        yield return new("P04 tarjeta terminada en 0000 se rechaza con motivo", TerminadaEnCerosSeRechaza);
        yield return new("P05 un pago se resuelve una sola vez", ResolucionUnica);
        yield return new("P06 solo el usuario que pagó es dueño del pago", DuenoDelPago);
        yield return new("P07 restaurar conserva el estado guardado", RestaurarConservaEstado);
    }

    public static Pago Nuevo(string numeroDeTarjeta = "4111111111111111", string usuario = "juan")
    {
        return Pago.Registrar(Guid.NewGuid(),
            new ReservaAPagar(Guid.NewGuid(), usuario, "Model Y", 1500.50m),
            new DatosDelPago(TarjetaTests.Valida(numeroDeTarjeta), "http://web:8080/api/webhooks/prueba"));
    }

    private static Task PagoNuevo()
    {
        Pago pago = Pago.Registrar(Guid.NewGuid(),
            new ReservaAPagar(Guid.NewGuid(), "  juan ", " Model Y ", 1500.50m),
            new DatosDelPago(TarjetaTests.Valida(), null));
        Exigir(pago.EstaPendiente && pago.Importe == 1500.50m, "Nace pendiente con el importe reservado");
        Exigir(pago.Usuario == "juan" && pago.Modelo == "Model Y", "Usuario y modelo recortados");
        Exigir(pago.Procesado is null && pago.MotivoDeRechazo is null && pago.UrlWebhook is null,
            "Sin resolución, sin motivo y sin webhook");
        Exigir(pago.Creado.Kind == DateTimeKind.Utc, "La fecha de creación está en UTC");
        return Task.CompletedTask;
    }

    private static async Task RegistroInvalido()
    {
        DatosDelPago datos = new(TarjetaTests.Valida(), null);
        ReservaAPagar valida = new(Guid.NewGuid(), "juan", "Model Y", 10);
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(Guid.Empty, valida, datos));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), valida with { IdReserva = Guid.Empty }, datos));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), valida with { Usuario = " " }, datos));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), valida with { Modelo = "" }, datos));
        await Excepcion<DatosInvalidosException>(() => Pago.Registrar(
            Guid.NewGuid(), valida with { Importe = 0 }, datos));
    }

    private static Task TarjetaComunSeAcredita()
    {
        Pago pago = Nuevo();
        pago.Resolver(new AprobacionPorTarjeta());
        Exigir(pago.Estado == EstadoDePago.Acreditado && !pago.EstaRechazado, "Debe acreditarse");
        Exigir(pago.MotivoDeRechazo is null && pago.Procesado is not null,
            "Acreditado sin motivo y con fecha de procesado");
        return Task.CompletedTask;
    }

    private static Task TerminadaEnCerosSeRechaza()
    {
        Pago pago = Nuevo("4111111111110000");
        pago.Resolver(new AprobacionPorTarjeta());
        Exigir(pago.EstaRechazado, "Debe rechazarse");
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
        Pago pago = Nuevo(usuario: "Juan");
        Exigir(pago.FueHechoPor("juan") && pago.FueHechoPor(" JUAN "), "Sin distinguir mayúsculas");
        Exigir(!pago.FueHechoPor("andres"), "Otro usuario no es el dueño");
        return Task.CompletedTask;
    }

    private static Task RestaurarConservaEstado()
    {
        Pago original = Nuevo("4111111111110000");
        original.Resolver(new AprobacionPorTarjeta());
        LecturaDePago guardado = original.TomarLectura() with
        {
            Creado = DateTime.SpecifyKind(original.Creado, DateTimeKind.Unspecified)
        };
        Pago restaurado = Pago.Restaurar(guardado);
        Exigir(restaurado.TomarLectura() == original.TomarLectura(), "La lectura debe ser idéntica");
        Exigir(restaurado.Creado.Kind == DateTimeKind.Utc, "Las fechas vuelven en UTC");
        return Task.CompletedTask;
    }
}
