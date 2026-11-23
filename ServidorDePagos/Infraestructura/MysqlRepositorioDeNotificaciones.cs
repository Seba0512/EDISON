using MySqlConnector;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Infraestructura;

internal sealed class MysqlRepositorioDeNotificaciones : IRepositorioDeNotificaciones
{
    // Tope por vuelta: si SP estuvo caído mucho tiempo, los avisos salen en tandas y no todos juntos.
    private const int VencidasPorVuelta = 50;
    private const int LargoMaximoDelError = 300;

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlRepositorioDeNotificaciones(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task<IReadOnlyList<NotificacionPendiente>> ListarVencidasAsync(
        DateTime ahora, CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(
            "SELECT id_pago, intentos FROM notificaciones_pendientes " +
            "WHERE enviado IS NULL AND proximo_envio <= @ahora ORDER BY proximo_envio LIMIT @tope",
            conexion);
        consulta.Parameters.AddWithValue("@ahora", ahora);
        consulta.Parameters.AddWithValue("@tope", VencidasPorVuelta);
        return await LeerAsync(consulta, token);
    }

    public async Task<NotificacionPendiente?> BuscarPendienteAsync(Guid idPago, CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(
            "SELECT id_pago, intentos FROM notificaciones_pendientes WHERE id_pago = @id AND enviado IS NULL",
            conexion);
        consulta.Parameters.AddWithValue("@id", idPago.ToString());
        IReadOnlyList<NotificacionPendiente> encontradas = await LeerAsync(consulta, token);
        return encontradas.Count == 0 ? null : encontradas[0];
    }

    public Task MarcarEnviadaAsync(Guid idPago, DateTime enviado, CancellationToken token = default)
    {
        return EjecutarAsync(
            "UPDATE notificaciones_pendientes SET enviado = @enviado, proximo_envio = NULL, " +
            "ultimo_error = NULL WHERE id_pago = @id",
            comando => comando.Parameters.AddWithValue("@enviado", enviado), idPago, token);
    }

    public Task ReprogramarAsync(NotificacionPendiente notificacion, DateTime proximoEnvio, string error,
        CancellationToken token = default)
    {
        return EjecutarAsync(
            "UPDATE notificaciones_pendientes SET intentos = @intentos, proximo_envio = @proximo, " +
            "ultimo_error = @error WHERE id_pago = @id",
            comando =>
            {
                comando.Parameters.AddWithValue("@intentos", notificacion.Intentos);
                comando.Parameters.AddWithValue("@proximo", proximoEnvio);
                comando.Parameters.AddWithValue("@error", Recortar(error));
            },
            notificacion.IdPago, token);
    }

    public Task DescartarAsync(Guid idPago, string error, CancellationToken token = default)
    {
        return EjecutarAsync(
            "UPDATE notificaciones_pendientes SET intentos = intentos + 1, proximo_envio = NULL, " +
            "ultimo_error = @error WHERE id_pago = @id",
            comando => comando.Parameters.AddWithValue("@error", Recortar(error)), idPago, token);
    }

    // Upsert: un acreditado ya tiene su fila, pero si alguien la borró a mano se vuelve a crear.
    public Task ProgramarAhoraAsync(Guid idPago, DateTime ahora, CancellationToken token = default)
    {
        return EjecutarAsync(
            "INSERT INTO notificaciones_pendientes (id_pago, intentos, proximo_envio) VALUES (@id, 0, @ahora) " +
            "ON DUPLICATE KEY UPDATE intentos = 0, proximo_envio = @ahora, enviado = NULL, ultimo_error = NULL",
            comando => comando.Parameters.AddWithValue("@ahora", ahora), idPago, token);
    }

    private async Task EjecutarAsync(string sql, Action<MySqlCommand> cargarParametros, Guid idPago,
        CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand comando = new(sql, conexion);
        comando.Parameters.AddWithValue("@id", idPago.ToString());
        cargarParametros(comando);
        await comando.ExecuteNonQueryAsync(token);
    }

    private static async Task<IReadOnlyList<NotificacionPendiente>> LeerAsync(
        MySqlCommand consulta, CancellationToken token)
    {
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        List<NotificacionPendiente> notificaciones = new();
        while (await lector.ReadAsync(token))
        {
            notificaciones.Add(new NotificacionPendiente(lector.GetGuid(0), lector.GetInt32(1)));
        }

        return notificaciones;
    }

    private static string Recortar(string error)
    {
        return error.Length <= LargoMaximoDelError ? error : error[..LargoMaximoDelError];
    }
}
