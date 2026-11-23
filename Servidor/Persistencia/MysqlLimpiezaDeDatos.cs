using MySqlConnector;

namespace Servidor.Persistencia;

// Descarta todos los datos del sistema. Se usa al arrancar después de un cierre inseguro, antes de
// aceptar clientes, así que no compite con ninguna otra operación.
internal sealed class MysqlLimpiezaDeDatos
{
    // Hijas antes que padres, por las claves foráneas. Una sola transacción: la base queda entera o
    // vacía, nunca a medias.
    private static readonly string[] TablasEnOrden =
    {
        "eventos_salientes", "ventas", "actividades", "secuencias_comprobantes", "reservas", "modelos", "usuarios"
    };

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlLimpiezaDeDatos(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task<int> BorrarTodoAsync(CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(token);
        int filas = 0;
        foreach (string tabla in TablasEnOrden)
        {
            await using MySqlCommand comando = new($"DELETE FROM {tabla}", conexion, transaccion);
            filas += await comando.ExecuteNonQueryAsync(token);
        }

        await transaccion.CommitAsync(token);
        return filas;
    }
}
