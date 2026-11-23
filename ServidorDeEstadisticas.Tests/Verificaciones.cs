namespace ServidorDeEstadisticas.Tests;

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

    public static TExcepcion Excepcion<TExcepcion>(Action accion)
        where TExcepcion : Exception
    {
        try
        {
            accion();
        }
        catch (TExcepcion esperada)
        {
            return esperada;
        }

        throw new InvalidOperationException($"Se esperaba {typeof(TExcepcion).Name}");
    }
}
