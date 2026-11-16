using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// La tarjeta valida lo que escribe el comprador y solo conserva los últimos dígitos.
internal static class TarjetaTests
{
    private static readonly DateTime Hoy = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("T01 tarjeta válida guarda solo los últimos cuatro dígitos", SoloUltimosDigitos);
        yield return new("T02 número con largo o caracteres inválidos se rechaza", NumeroInvalido);
        yield return new("T03 vence a fin del mes indicado", Vencimiento);
        yield return new("T04 vencimiento mal formado se rechaza", VencimientoMalFormado);
        yield return new("T05 código de seguridad de 3 o 4 dígitos", CodigoDeSeguridad);
    }

    public static Tarjeta Valida(string numero = "4111 1111 1111 1111")
    {
        return Tarjeta.Crear(new DatosDeTarjeta(numero, "12/30", "123"), Hoy);
    }

    private static Task SoloUltimosDigitos()
    {
        Tarjeta tarjeta = Tarjeta.Crear(new DatosDeTarjeta("4000-1234-5678-9010", "12/30", "123"), Hoy);
        Exigir(tarjeta.UltimosDigitos == "9010", "Debe conservar los últimos cuatro dígitos");
        Exigir(tarjeta.Enmascarada == "**** **** **** 9010", "Debe mostrarse enmascarada");
        Exigir(tarjeta.TerminaEn("010") && !tarjeta.TerminaEn("0000"), "TerminaEn compara el final");
        return Task.CompletedTask;
    }

    private static async Task NumeroInvalido()
    {
        await Excepcion<DatosInvalidosException>(() => Valida("4111 1111 111"));
        await Excepcion<DatosInvalidosException>(() => Valida("4111 1111 1111 1111 1111"));
        await Excepcion<DatosInvalidosException>(() => Valida("4111 1111 1111 111a"));
        await Excepcion<DatosInvalidosException>(() => Valida(""));
    }

    private static async Task Vencimiento()
    {
        Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", "11/26", "123"), Hoy);
        DateTime ultimoInstanteDelMes = new(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc);
        Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", "11/26", "123"), ultimoInstanteDelMes);
        await Excepcion<DatosInvalidosException>(
            () => Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", "10/26", "123"), Hoy));
    }

    private static async Task VencimientoMalFormado()
    {
        foreach (string vencimiento in new[] { "13/26", "1/26", "2026-12", "", "12/2030" })
        {
            await Excepcion<DatosInvalidosException>(
                () => Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", vencimiento, "123"), Hoy));
        }
    }

    private static async Task CodigoDeSeguridad()
    {
        Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", "12/30", "1234"), Hoy);
        foreach (string codigo in new[] { "12", "12345", "12a", "" })
        {
            await Excepcion<DatosInvalidosException>(
                () => Tarjeta.Crear(new DatosDeTarjeta("4111111111111111", "12/30", codigo), Hoy));
        }
    }
}
