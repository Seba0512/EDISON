using MySqlConnector;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Repositorios;

namespace Servidor.Persistencia;

internal sealed class MysqlRepositorioDeReservas : IRepositorioDeReservas
{
    private const string Columnas =
        "id, usuario, modelo_id, nombre_modelo, estado, fecha_creacion, ultima_actualizacion, precio_aprobado, fecha_aprobacion, numero_comprobante, precio_reserva, id_pago_en_curso";

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlRepositorioDeReservas(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task AgregarAsync(Reserva reserva, Actividad actividad)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync();
        await using (MySqlCommand comando = new(
            $"INSERT INTO reservas ({Columnas}) " +
            "VALUES (@id, @usuario, @modeloId, @nombreModelo, @estado, @fechaCreacion, @ultimaActualizacion, @precioAprobado, @fechaAprobacion, @numeroComprobante, @precioReserva, @idPagoEnCurso)",
            conexion,
            transaccion))
        {
            comando.Parameters.AddWithValue("@id", reserva.Id.ToString());
            comando.Parameters.AddWithValue("@usuario", reserva.NombreSolicitante);
            comando.Parameters.AddWithValue("@modeloId", reserva.ModeloId);
            comando.Parameters.AddWithValue("@nombreModelo", reserva.NombreModelo);
            comando.Parameters.AddWithValue("@estado", reserva.Estado.ToString());
            comando.Parameters.AddWithValue("@fechaCreacion", reserva.FechaCreacion);
            comando.Parameters.AddWithValue("@ultimaActualizacion", reserva.UltimaActualizacion);
            comando.Parameters.AddWithValue("@precioAprobado", reserva.PrecioAprobado);
            comando.Parameters.AddWithValue("@fechaAprobacion", reserva.FechaAprobacion);
            comando.Parameters.AddWithValue("@numeroComprobante", reserva.NumeroComprobante);
            comando.Parameters.AddWithValue("@precioReserva", reserva.PrecioReservado);
            comando.Parameters.AddWithValue("@idPagoEnCurso", reserva.IdPagoEnCurso?.ToString());
            await comando.ExecuteNonQueryAsync();
        }

        await MysqlRepositorioDeActividades.InsertarAsync(
            conexion, transaccion, reserva.NombreSolicitante, actividad);
        await transaccion.CommitAsync();
    }

    public async Task<Reserva?> BuscarAsync(Guid idReserva)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlCommand consulta = new(
            $"SELECT {Columnas} FROM reservas WHERE id = @id", conexion);
        consulta.Parameters.AddWithValue("@id", idReserva.ToString());
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
        return await lector.ReadAsync() ? Leer(lector) : null;
    }

    public async Task ActualizarEstadoAsync(Reserva reserva, Actividad? actividad,
        IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync();
        long? numero = await NumeroParaAprobacionAsync(reserva, conexion, transaccion);
        await using (MySqlCommand comando = new(
            "UPDATE reservas SET estado = @estado, ultima_actualizacion = @ultimaActualizacion, " +
            "precio_aprobado = COALESCE(precio_aprobado, @precioAprobado), " +
            "fecha_aprobacion = COALESCE(fecha_aprobacion, @fechaAprobacion), " +
            "numero_comprobante = COALESCE(numero_comprobante, @numeroComprobante), " +
            "id_pago_en_curso = @idPagoEnCurso WHERE id = @id",
            conexion,
            transaccion))
        {
            comando.Parameters.AddWithValue("@estado", reserva.Estado.ToString());
            comando.Parameters.AddWithValue("@ultimaActualizacion", reserva.UltimaActualizacion);
            comando.Parameters.AddWithValue("@id", reserva.Id.ToString());
            comando.Parameters.AddWithValue("@precioAprobado", reserva.PrecioAprobado);
            comando.Parameters.AddWithValue("@fechaAprobacion", reserva.FechaAprobacion);
            comando.Parameters.AddWithValue("@numeroComprobante", numero);
            comando.Parameters.AddWithValue("@idPagoEnCurso", reserva.IdPagoEnCurso?.ToString());
            await comando.ExecuteNonQueryAsync();
        }

        if (actividad is not null)
        {
            await MysqlRepositorioDeActividades.InsertarAsync(
                conexion, transaccion, reserva.NombreSolicitante, actividad);
        }

        await MysqlEventosSalientes.InsertarAsync(conexion, transaccion, eventos);
        await transaccion.CommitAsync();
    }

    private static async Task<long?> NumeroParaAprobacionAsync(
        Reserva reserva, MySqlConnection conexion, MySqlTransaction transaccion)
    {
        string usuario;
        string modelo;
        // El bloqueo impide asignar dos veces al mismo id, incluso desde conexiones diferentes.
        await using (MySqlCommand consulta = new(
            "SELECT numero_comprobante, fecha_aprobacion, usuario, nombre_modelo FROM reservas WHERE id = @id FOR UPDATE",
            conexion, transaccion))
        {
            consulta.Parameters.AddWithValue("@id", reserva.Id.ToString());
            await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
            if (!await lector.ReadAsync()) throw new InvalidOperationException($"No existe la reserva {reserva.Id}");
            if (!lector.IsDBNull(0)) return lector.GetInt64(0);
            // Una aprobación histórica sin número conserva el nombre GUID para siempre.
            if (!lector.IsDBNull(1) || reserva.Estado != EstadoDeReserva.Confirmada
                || reserva.PrecioAprobado is not > 0 || reserva.FechaAprobacion is null) return null;
            usuario = lector.GetString(2);
            modelo = lector.GetString(3);
        }

        // InnoDB serializa esta fila por comprador/modelo. Un rollback revierte también el contador.
        await using (MySqlCommand asignar = new(
            "INSERT INTO secuencias_comprobantes (usuario, nombre_modelo, ultimo_numero) VALUES (@usuario, @modelo, 1) " +
            "ON DUPLICATE KEY UPDATE ultimo_numero = ultimo_numero + 1", conexion, transaccion))
        {
            asignar.Parameters.AddWithValue("@usuario", usuario);
            asignar.Parameters.AddWithValue("@modelo", modelo);
            await asignar.ExecuteNonQueryAsync();
        }

        await using MySqlCommand numero = new(
            "SELECT ultimo_numero FROM secuencias_comprobantes WHERE usuario = @usuario AND nombre_modelo = @modelo",
            conexion, transaccion);
        numero.Parameters.AddWithValue("@usuario", usuario);
        numero.Parameters.AddWithValue("@modelo", modelo);
        return Convert.ToInt64(await numero.ExecuteScalarAsync());
    }

    public Task<IReadOnlyList<Reserva>> ListarDeAsync(string nombreUsuario)
        => ListarAsync("WHERE usuario = @valor ORDER BY fecha_creacion", nombreUsuario);

    public Task<IReadOnlyList<Reserva>> ListarPendientesAsync()
        => ListarAsync("WHERE estado = @valor ORDER BY fecha_creacion", nameof(EstadoDeReserva.Pendiente));

    public async Task<IReadOnlyList<Reserva>> ListarParaComprobantesAsync(CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(
            $"SELECT {Columnas} FROM reservas WHERE estado IN ('Confirmada', 'Cancelada', 'Vendida') ORDER BY fecha_creacion", conexion);
        List<Reserva> reservas = new();
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        while (await lector.ReadAsync(token))
        {
            reservas.Add(Leer(lector));
        }

        return reservas;
    }

    // Pago en curso: lo marca o lo libera el servidor de pagos. No cambia el estado ni deja actividad.
    public async Task ActualizarPagoEnCursoAsync(Reserva reserva)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlCommand comando = new(
            "UPDATE reservas SET id_pago_en_curso = @idPagoEnCurso WHERE id = @id", conexion);
        comando.Parameters.AddWithValue("@idPagoEnCurso", reserva.IdPagoEnCurso?.ToString());
        comando.Parameters.AddWithValue("@id", reserva.Id.ToString());
        await comando.ExecuteNonQueryAsync();
    }

    // Una unidad vendida sigue ocupando stock: cuenta igual que una confirmada.
    public Task<int> ContarConfirmadasAsync(int idModelo)
        => ContarAsync("estado IN ('Confirmada', 'Vendida')", idModelo);

    public Task<int> ContarActivasAsync(int idModelo)
        => ContarAsync("estado IN ('Pendiente', 'Confirmada', 'Vendida')", idModelo);

    private async Task<int> ContarAsync(string condicionDeEstado, int idModelo)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlCommand consulta = new(
            $"SELECT COUNT(*) FROM reservas WHERE modelo_id = @modeloId AND {condicionDeEstado}", conexion);
        consulta.Parameters.AddWithValue("@modeloId", idModelo);
        return Convert.ToInt32(await consulta.ExecuteScalarAsync());
    }

    private async Task<IReadOnlyList<Reserva>> ListarAsync(string filtro, object valor)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlCommand consulta = new($"SELECT {Columnas} FROM reservas {filtro}", conexion);
        consulta.Parameters.AddWithValue("@valor", valor);
        List<Reserva> reservas = new();
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
        while (await lector.ReadAsync())
        {
            reservas.Add(Leer(lector));
        }

        return reservas;
    }

    private static Reserva Leer(MySqlDataReader lector)
    {
        return Reserva.Restaurar(
            lector.GetGuid(0),
            lector.GetString(1),
            lector.IsDBNull(2) ? null : lector.GetInt32(2),
            lector.GetString(3),
            Enum.Parse<EstadoDeReserva>(lector.GetString(4)),
            lector.GetDateTime(5),
            lector.GetDateTime(6),
            lector.IsDBNull(7) ? null : lector.GetDecimal(7),
            lector.IsDBNull(8) ? null : lector.GetDateTime(8),
            lector.IsDBNull(9) ? null : lector.GetInt64(9),
            lector.GetDecimal(10),
            lector.IsDBNull(11) ? null : lector.GetGuid(11));
    }
}
