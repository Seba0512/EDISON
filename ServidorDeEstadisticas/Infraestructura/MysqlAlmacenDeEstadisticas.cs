using MySqlConnector;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Infraestructura;

// Cada proyección es una transacción propia sobre una conexión del pool.
internal sealed class MysqlAlmacenDeEstadisticas : IAlmacenDeEstadisticas
{
    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlAlmacenDeEstadisticas(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task<IProyeccionEnCurso> IniciarAsync(CancellationToken token)
    {
        MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        try
        {
            MySqlTransaction transaccion = await conexion.BeginTransactionAsync(token);
            return new MysqlProyeccionEnCurso(conexion, transaccion);
        }
        catch
        {
            await conexion.DisposeAsync();
            throw;
        }
    }
}

// Unidad de trabajo sobre una transacción. Si se descarta sin confirmar, MySQL deshace todo: ni el
// id del evento ni sus cifras quedan guardados, y la reentrega lo vuelve a proyectar.
internal sealed class MysqlProyeccionEnCurso : IProyeccionEnCurso
{
    private readonly MySqlConnection _conexion;
    private readonly MySqlTransaction _transaccion;

    public MysqlProyeccionEnCurso(MySqlConnection conexion, MySqlTransaction transaccion)
    {
        _conexion = conexion;
        _transaccion = transaccion;
    }

    public Task<bool> RegistrarEventoAsync(Guid idEvento, CancellationToken token)
    {
        return InsertarSiNoExisteAsync(
            "INSERT INTO eventos_procesados (id_evento, procesado) VALUES (@id, @ahora)",
            comando =>
            {
                comando.Parameters.AddWithValue("@id", idEvento.ToString("D"));
                comando.Parameters.AddWithValue("@ahora", DateTime.UtcNow);
            }, token);
    }

    // FOR UPDATE: si algún día hay más de un consumidor, dos eventos del mismo modelo no se pisan.
    public async Task<EstadisticaDeModelo> ObtenerParaActualizarAsync(string modelo, CancellationToken token)
    {
        await using MySqlCommand consulta = Comando(
            "SELECT modelo, reservas_confirmadas, reservas_canceladas, ventas, facturado, eliminado, " +
            "actualizada FROM modelos WHERE modelo = @modelo FOR UPDATE");
        consulta.Parameters.AddWithValue("@modelo", modelo);
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        return await lector.ReadAsync(token)
            ? EstadisticaDeModelo.Restaurar(Leer(lector))
            : EstadisticaDeModelo.Nueva(modelo);
    }

    public async Task GuardarAsync(EstadisticaDeModelo estadistica, CancellationToken token)
    {
        DatosDeEstadistica datos = estadistica.TomarDatos();
        await using MySqlCommand comando = Comando(
            "INSERT INTO modelos (modelo, reservas_confirmadas, reservas_canceladas, ventas, facturado, " +
            "eliminado, actualizada) VALUES (@modelo, @confirmadas, @canceladas, @ventas, @facturado, " +
            "@eliminado, @actualizada) ON DUPLICATE KEY UPDATE reservas_confirmadas = @confirmadas, " +
            "reservas_canceladas = @canceladas, ventas = @ventas, facturado = @facturado, " +
            "eliminado = @eliminado, actualizada = @actualizada");
        comando.Parameters.AddWithValue("@modelo", datos.Modelo);
        comando.Parameters.AddWithValue("@confirmadas", datos.ReservasConfirmadas);
        comando.Parameters.AddWithValue("@canceladas", datos.ReservasCanceladas);
        comando.Parameters.AddWithValue("@ventas", datos.Ventas);
        comando.Parameters.AddWithValue("@facturado", datos.Facturado);
        comando.Parameters.AddWithValue("@eliminado", datos.Eliminado);
        comando.Parameters.AddWithValue("@actualizada", datos.Actualizada);
        await comando.ExecuteNonQueryAsync(token);
    }

    public Task<bool> AgregarVentaAsync(VentaProyectada venta, CancellationToken token)
    {
        return InsertarSiNoExisteAsync(
            "INSERT INTO ventas (id_venta, modelo, importe, fecha) VALUES (@id, @modelo, @importe, @fecha)",
            comando =>
            {
                comando.Parameters.AddWithValue("@id", venta.IdVenta.ToString("D"));
                comando.Parameters.AddWithValue("@modelo", venta.Modelo);
                comando.Parameters.AddWithValue("@importe", venta.Importe);
                comando.Parameters.AddWithValue("@fecha", venta.Fecha);
            }, token);
    }

    public Task ConfirmarAsync(CancellationToken token) => _transaccion.CommitAsync(token);

    public async ValueTask DisposeAsync()
    {
        await _transaccion.DisposeAsync();
        await _conexion.DisposeAsync();
    }

    // La clave primaria es la barrera de idempotencia. En InnoDB un INSERT duplicado solo deshace
    // esa sentencia: la transacción sigue viva.
    private async Task<bool> InsertarSiNoExisteAsync(string sql, Action<MySqlCommand> parametros,
        CancellationToken token)
    {
        await using MySqlCommand comando = Comando(sql);
        parametros(comando);
        try
        {
            await comando.ExecuteNonQueryAsync(token);
            return true;
        }
        catch (MySqlException duplicado) when (duplicado.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return false;
        }
    }

    private MySqlCommand Comando(string sql) => new(sql, _conexion, _transaccion);

    private static DatosDeEstadistica Leer(MySqlDataReader lector) => new(
        lector.GetString(0), lector.GetInt32(1), lector.GetInt32(2), lector.GetInt32(3),
        lector.GetDecimal(4), lector.GetBoolean(5), FechaUtc.Normalizar(lector.GetDateTime(6)));
}
