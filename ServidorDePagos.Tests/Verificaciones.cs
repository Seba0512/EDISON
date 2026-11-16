namespace ServidorDePagos.Tests;

internal sealed record Prueba(string Nombre, Func<Task> Ejecutar);

internal static class Verificaciones
{
    public static void Exigir(bool condicion, string mensaje)
    {
        if (!condicion)
        {
            throw new InvalidOperationException(mensaje);
        }
    }

    public static async Task<TExcepcion> Excepcion<TExcepcion>(Func<Task> accion)
        where TExcepcion : Exception
    {
        try
        {
            await accion();
        }
        catch (TExcepcion esperada)
        {
            return esperada;
        }

        throw new InvalidOperationException($"Se esperaba {typeof(TExcepcion).Name}");
    }

    public static Task<TExcepcion> Excepcion<TExcepcion>(Action accion)
        where TExcepcion : Exception
    {
        return Excepcion<TExcepcion>(() =>
        {
            accion();
            return Task.CompletedTask;
        });
    }
}
