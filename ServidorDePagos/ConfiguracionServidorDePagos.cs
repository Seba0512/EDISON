using Common;
using MySqlConnector;

namespace ServidorDePagos;

// Todo lo que depende del entorno llega por variables de entorno, igual que en el servidor
// principal. Los valores por defecto sirven para correrlo fuera de Docker contra un MySQL local.
internal sealed class ConfiguracionServidorDePagos
{
    private const string CadenaDeConexionPorDefecto =
        "Server=127.0.0.1;Port=3306;Database=pagos;User=edison;Password=edison;CharSet=utf8mb4";
    private const int PuertoPorDefecto = 5003;

    public int Puerto { get; private init; }
    public string CadenaDeConexion { get; private init; } = string.Empty;

    public static ConfiguracionServidorDePagos Cargar()
    {
        return new ConfiguracionServidorDePagos
        {
            Puerto = ConfiguracionDeLaAplicacion.LeerPuerto("PAGOS_PUERTO", PuertoPorDefecto),
            CadenaDeConexion = LeerCadenaDeConexion()
        };
    }

    // Se valida al arrancar: una cadena mal formada se informa como configuración inválida y no
    // como una excepción de .NET la primera vez que se abre una conexión.
    private static string LeerCadenaDeConexion()
    {
        string cadena = ConfiguracionDeLaAplicacion.Leer(
            "PAGOS_MYSQL_CADENA_CONEXION", CadenaDeConexionPorDefecto);
        try
        {
            _ = new MySqlConnectionStringBuilder(cadena);
            return cadena;
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException(
                "La variable 'PAGOS_MYSQL_CADENA_CONEXION' no es una cadena de conexión válida: " +
                excepcion.Message);
        }
    }
}
