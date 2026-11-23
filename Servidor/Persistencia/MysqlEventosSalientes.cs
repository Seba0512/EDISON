using System.Text;
using MySqlConnector;
using Servidor.Dominio.Eventos;

namespace Servidor.Persistencia;

// Outbox (§7.2): la tabla eventos_salientes. Los repositorios insertan los eventos dentro de su
// propia transacción, así un cambio y sus eventos se confirman o se pierden juntos; el publicador
// los lee después, los manda a RabbitMQ y los marca. Si el broker está caído, esperan acá (SP2).
internal sealed class MysqlEventosSalientes
{
    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlEventosSalientes(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public static async Task InsertarAsync(MySqlConnection conexion, MySqlTransaction transaccion,
        IReadOnlyCollection<EventoDeIntegracion>? eventos)
    {
        foreach (EventoDeIntegracion evento in eventos ?? Array.Empty<EventoDeIntegracion>())
        {
            await using MySqlCommand comando = new(
                "INSERT INTO eventos_salientes (id, routing_key, cuerpo, creado) " +
                "VALUES (@id, @ruta, @cuerpo, @creado)", conexion, transaccion);
            comando.Parameters.AddWithValue("@id", evento.Id.ToString());
            comando.Parameters.AddWithValue("@ruta", evento.Ruta);
            comando.Parameters.AddWithValue("@cuerpo", Encoding.UTF8.GetString(evento.Cuerpo));
            comando.Parameters.AddWithValue("@creado", evento.CreadoUtc);
            await comando.ExecuteNonQueryAsync();
        }
    }

    // Los más viejos primero, para que cada consumidor reciba los cambios en el orden en que pasaron.
    public async Task<IReadOnlyList<EventoDeIntegracion>> ListarPendientesAsync(int maximo, CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(
            "SELECT id, routing_key, cuerpo, creado FROM eventos_salientes " +
            "WHERE publicado IS NULL ORDER BY creado, id LIMIT @maximo", conexion);
        consulta.Parameters.AddWithValue("@maximo", maximo);
        List<EventoDeIntegracion> eventos = new();
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        while (await lector.ReadAsync(token))
        {
            eventos.Add(new EventoDeIntegracion(
                lector.GetGuid(0),
                lector.GetString(1),
                Encoding.UTF8.GetBytes(lector.GetString(2)),
                DateTime.SpecifyKind(lector.GetDateTime(3), DateTimeKind.Utc)));
        }

        return eventos;
    }

    public Task MarcarPublicadoAsync(Guid idEvento, CancellationToken token)
        => ActualizarAsync("publicado = @ahora, intentos = intentos + 1", idEvento, token);

    // El broker lo rechazó o no lo pudo enrutar: queda pendiente y se vuelve a intentar.
    public Task RegistrarFalloAsync(Guid idEvento, CancellationToken token)
        => ActualizarAsync("intentos = intentos + 1", idEvento, token);

    private async Task ActualizarAsync(string asignaciones, Guid idEvento, CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand comando = new(
            $"UPDATE eventos_salientes SET {asignaciones} WHERE id = @id", conexion);
        comando.Parameters.AddWithValue("@ahora", DateTime.UtcNow);
        comando.Parameters.AddWithValue("@id", idEvento.ToString());
        await comando.ExecuteNonQueryAsync(token);
    }
}
