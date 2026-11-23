using Common;
using MySqlConnector;

namespace ServidorDePagos.Infraestructura;

// Punto único para abrir conexiones a la base de pagos. MySqlConnector mantiene un pool, así que
// abrir una conexión por operación es barato y evita compartirla entre pedidos concurrentes.
internal sealed class FabricaDeConexionesMysql
{
    private const int AccesoDenegadoALaBase = 1044;
    private const int BaseInexistente = 1049;
    private const int TablaInexistente = 1146;

    private readonly string _cadenaDeConexion;

    public FabricaDeConexionesMysql(string cadenaDeConexion)
    {
        _cadenaDeConexion = cadenaDeConexion;
    }

    public async Task<MySqlConnection> AbrirAsync(CancellationToken token = default)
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

    // En Docker el contenedor de MySQL tarda más en arrancar que el servicio: se reintenta con
    // Task.Delay antes de rendirse.
    public async Task EsperarDisponibilidadAsync(
        int intentos, TimeSpan demoraEntreIntentos, CancellationToken token)
    {
        int intento = 1;
        while (!await BaseRespondeAsync(intento, intentos, token))
        {
            await Task.Delay(demoraEntreIntentos, token);
            intento++;
        }

        Console.WriteLine("Conexión con la base de pagos establecida.");
    }

    // Devuelve false si la base no respondió y quedan intentos. En el último intento la excepción
    // sigue de largo, así que el bucle de arriba siempre termina.
    private async Task<bool> BaseRespondeAsync(int intento, int intentos, CancellationToken token)
    {
        try
        {
            await using MySqlConnection conexion = await AbrirAsync(token);
            await using MySqlCommand consulta = new("SELECT 1 FROM pagos LIMIT 0", conexion);
            await consulta.ExecuteScalarAsync(token);
            return true;
        }
        catch (MySqlException excepcion)
            when (excepcion.Number is AccesoDenegadoALaBase or BaseInexistente or TablaInexistente)
        {
            throw new ConfiguracionInvalidaException(
                "La base 'pagos' no existe o el usuario no tiene permisos. Se crea con " +
                "db/02-pagos.sql, que MySQL solo ejecuta con el volumen vacío (docker compose down -v).");
        }
        catch (MySqlException excepcion) when (intento < intentos)
        {
            Console.WriteLine(
                $"MySQL no está disponible todavía (intento {intento} de {intentos}): {excepcion.Message}");
            return false;
        }
    }
}
