namespace ClienteAdministrativo.Remoto;

// Deadline de las llamadas unarias (§6.3): sin él, un servidor colgado dejaría la consola trabada
// para siempre. El seguimiento en vivo no lo usa porque dura lo que el administrador quiera.
internal static class PlazoDeLlamada
{
    public static readonly TimeSpan Duracion = TimeSpan.FromSeconds(5);

    public static DateTime Vencimiento() => DateTime.UtcNow.Add(Duracion);
}
