using Common;
using Contratos.Mensajeria;
using MySqlConnector;

namespace ServidorDeEstadisticas;

// Todo lo que depende del entorno llega por variables de entorno (§11.3) y se valida al arrancar.
// Los valores por defecto sirven para correrlo fuera de Docker contra servicios locales.
internal sealed class ConfiguracionServidorDeEstadisticas
{
    private const string CadenaDeConexionPorDefecto =
        "Server=127.0.0.1;Port=3306;Database=estadisticas;User=edison;Password=edison;CharSet=utf8mb4";

    private ConfiguracionServidorDeEstadisticas(string cadenaDeConexion, OpcionesRabbit rabbit)
    {
        CadenaDeConexion = cadenaDeConexion;
        Rabbit = rabbit;
    }

    public string CadenaDeConexion { get; }
    public OpcionesRabbit Rabbit { get; }

    public static ConfiguracionServidorDeEstadisticas Cargar()
        => new(LeerCadenaDeConexion(), OpcionesRabbit.Cargar());

    private static string LeerCadenaDeConexion()
    {
        string cadena = ConfiguracionDeLaAplicacion.Leer("MYSQL_CADENA_CONEXION", CadenaDeConexionPorDefecto);
        try
        {
            _ = new MySqlConnectionStringBuilder(cadena);
            return cadena;
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException(
                "La variable 'MYSQL_CADENA_CONEXION' no es una cadena de conexión válida: " +
                excepcion.Message);
        }
    }
}
