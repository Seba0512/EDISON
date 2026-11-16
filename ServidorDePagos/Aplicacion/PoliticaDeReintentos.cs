namespace ServidorDePagos.Aplicacion;

// Espera exponencial entre intentos de aviso (§5 A.7): 2, 4, 8... segundos hasta un máximo de 60.
// Así un SP caído no recibe una avalancha de reintentos cuando vuelve.
public sealed class PoliticaDeReintentos
{
    public static readonly PoliticaDeReintentos PorDefecto =
        new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60));

    private readonly TimeSpan _primeraEspera;
    private readonly TimeSpan _esperaMaxima;

    public PoliticaDeReintentos(TimeSpan primeraEspera, TimeSpan esperaMaxima)
    {
        _primeraEspera = primeraEspera;
        _esperaMaxima = esperaMaxima;
    }

    // intentos: los que ya fallaron, desde 1.
    public TimeSpan EsperaTras(int intentos)
    {
        double factor = Math.Pow(2, Math.Max(0, intentos - 1));
        double milisegundos = Math.Min(_primeraEspera.TotalMilliseconds * factor, _esperaMaxima.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(milisegundos);
    }
}
