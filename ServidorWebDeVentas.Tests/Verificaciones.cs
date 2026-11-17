namespace ServidorWebDeVentas.Tests;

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

    // Espera a que se cumpla algo que pasa en segundo plano (el procesador de pagos).
    public static Task EsperarAsync(Func<bool> condicion)
    {
        return EsperarAsync(() => Task.FromResult(condicion()));
    }

    public static async Task EsperarAsync(Func<Task<bool>> condicion)
    {
        DateTime limite = DateTime.UtcNow.AddSeconds(5);
        while (!await condicion())
        {
            if (DateTime.UtcNow > limite)
            {
                throw new TimeoutException("No se cumplió la condición esperada a tiempo");
            }

            await Task.Delay(50);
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
