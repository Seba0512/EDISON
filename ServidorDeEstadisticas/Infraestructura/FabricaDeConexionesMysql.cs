using Common;
using MySqlConnector;

namespace ServidorDeEstadisticas.Infraestructura;

// Punto único para abrir conexiones a la base de estadísticas. MySqlConnector mantiene un pool,
// así que abrir una conexión por evento es barato.
internal sealed class FabricaDeConexionesMysql
{
    private readonly string _cadenaDeConexion;

    public FabricaDeConexionesMysql(string cadenaDeConexion)
    {
        _cadenaDeConexion = cadenaDeConexion;
    }

    public async Task<MySqlConnection> AbrirAsync(CancellationToken token)
    {
        MySqlConnection conexion = new(_cadenaDeConexion);
        try
        {
            await conexion.OpenAsync(token);
            return conexion;
        }
        catch
        {
            await conexion.DisposeAsync();
            throw;
        }
    }

    // Base inexistente, tabla inexistente o usuario sin permisos: se arregla aplicando
    // db/03-estadisticas.sql, no reintentando el evento hasta mandarlo a la cola de muertos.
    public static bool EsFaltaDeEsquema(MySqlException error)
        => error.ErrorCode is MySqlErrorCode.DatabaseAccessDenied or MySqlErrorCode.UnknownDatabase
            or MySqlErrorCode.NoSuchTable or MySqlErrorCode.TableAccessDenied;

    // En Docker el contenedor de MySQL tarda más en arrancar que el servicio. Si la base no tiene
    // el esquema, el arranque falla con un mensaje que dice cómo crearlo.
    public async Task EsperarDisponibilidadAsync(int intentos, TimeSpan demora, CancellationToken token)
    {
        for (int intento = 1; !await BaseRespondeAsync(intento, intentos, token); intento++)
        {
            await Task.Delay(demora, token);
        }
    }

    private async Task<bool> BaseRespondeAsync(int intento, int intentos, CancellationToken token)
    {
        try
        {
            await using MySqlConnection conexion = await AbrirAsync(token);
            await using MySqlCommand consulta = new(
                "SELECT 1 FROM modelos, ventas, eventos_procesados LIMIT 0", conexion);
            await consulta.ExecuteScalarAsync(token);
            return true;
        }
        catch (MySqlException error) when (EsFaltaDeEsquema(error))
        {
            throw new ConfiguracionInvalidaException(
                "La base 'estadisticas' no existe o el usuario no tiene permisos. Se crea con " +
                "db/03-estadisticas.sql, que MySQL solo ejecuta con el volumen vacío: aplicarlo a " +
                $"mano como root o hacer docker compose down -v ({error.Message})");
        }
        catch (MySqlException error) when (intento < intentos)
        {
            Console.WriteLine($"MySQL no está disponible todavía (intento {intento} de {intentos}): " +
                              error.Message);
            return false;
        }
    }
}
