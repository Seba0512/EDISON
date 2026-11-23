using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// La tarjeta valida el número del contrato (§8.2) y solo conserva los últimos dígitos.
internal static class TarjetaTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("T01 tarjeta válida guarda solo los últimos cuatro dígitos", SoloUltimosDigitos);
        yield return new("T02 solo dígitos, entre 13 y 19", NumeroInvalido);
        yield return new("T03 restaurar exige cuatro dígitos", RestaurarExigeCuatroDigitos);
    }

    public static Tarjeta Valida(string numero = "4111111111111111")
    {
        return Tarjeta.Crear(numero);
    }

    private static Task SoloUltimosDigitos()
    {
        Tarjeta tarjeta = Tarjeta.Crear("4000123456789010");
        Exigir(tarjeta.UltimosDigitos == "9010", "Debe conservar los últimos cuatro dígitos");
        Exigir(tarjeta.Enmascarada == "**** **** **** 9010", "Debe mostrarse enmascarada");
        Exigir(tarjeta.TerminaEn("010") && !tarjeta.TerminaEn("0000"), "TerminaEn compara el final");
        Tarjeta.Crear("4000123456789");
        Tarjeta.Crear("4000123456789012345");
        return Task.CompletedTask;
    }

    private static async Task NumeroInvalido()
    {
        string?[] invalidos =
        {
            "400012345678", "40001234567890123456", "4111 1111 1111 1111", "4111-1111-1111-1111",
            "411111111111111a", "", null
        };
        foreach (string? numero in invalidos)
        {
            await Excepcion<DatosInvalidosException>(() => Tarjeta.Crear(numero));
        }
    }

    private static async Task RestaurarExigeCuatroDigitos()
    {
        Exigir(Tarjeta.Restaurar("0000").UltimosDigitos == "0000", "Restaura los dígitos guardados");
        await Excepcion<DominioException>(() => Tarjeta.Restaurar("12a4"));
        await Excepcion<DominioException>(() => Tarjeta.Restaurar("123"));
    }
}
