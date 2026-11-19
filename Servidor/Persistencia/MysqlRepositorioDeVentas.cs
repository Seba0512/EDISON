using MySqlConnector;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Repositorios;

namespace Servidor.Persistencia;

internal sealed class MysqlRepositorioDeVentas : IRepositorioDeVentas
{
    private const string Columnas = "id, id_reserva, id_pago, usuario, nombre_modelo, importe, fecha";

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlRepositorioDeVentas(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task<Venta?> BuscarPorPagoAsync(Guid idPago)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlCommand consulta = new($"SELECT {Columnas} FROM ventas WHERE id_pago = @idPago", conexion);
        consulta.Parameters.AddWithValue("@idPago", idPago.ToString());
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
        return await lector.ReadAsync() ? Leer(lector) : null;
    }

    // Venta, reserva Vendida, actividad y evento en una transacción: o queda todo o no queda nada.
    public async Task<bool> RegistrarAsync(Venta venta, Reserva reservaVendida, Actividad actividad,
        IReadOnlyCollection<EventoDeIntegracion> eventos)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync();
        if (!await InsertarVentaAsync(venta, conexion, transaccion))
        {
            await transaccion.RollbackAsync();
            return false;
        }

        await MarcarVendidaAsync(reservaVendida, venta.IdPago, conexion, transaccion);
        await MysqlRepositorioDeActividades.InsertarAsync(
            conexion, transaccion, reservaVendida.NombreSolicitante, actividad);
        await MysqlEventosSalientes.InsertarAsync(conexion, transaccion, eventos);
        await transaccion.CommitAsync();
        return true;
    }

    // UNIQUE(id_pago) y UNIQUE(id_reserva): un pago genera una sola venta y una reserva se vende una
    // sola vez, aunque dos avisos lleguen a la vez.
    private static async Task<bool> InsertarVentaAsync(Venta venta, MySqlConnection conexion, MySqlTransaction transaccion)
    {
        await using MySqlCommand comando = new(
            $"INSERT INTO ventas ({Columnas}) VALUES (@id, @idReserva, @idPago, @usuario, @modelo, @importe, @fecha)",
            conexion, transaccion);
        comando.Parameters.AddWithValue("@id", venta.Id.ToString());
        comando.Parameters.AddWithValue("@idReserva", venta.IdReserva.ToString());
        comando.Parameters.AddWithValue("@idPago", venta.IdPago.ToString());
        comando.Parameters.AddWithValue("@usuario", venta.Comprador);
        comando.Parameters.AddWithValue("@modelo", venta.NombreModelo);
        comando.Parameters.AddWithValue("@importe", venta.Importe);
        comando.Parameters.AddWithValue("@fecha", venta.Fecha);
        try
        {
            await comando.ExecuteNonQueryAsync();
            return true;
        }
        catch (MySqlException duplicada) when (duplicada.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return false;
        }
    }

    // La condición repite en SQL lo que el dominio ya validó: solo se vende la confirmada que tiene
    // en curso justo este pago. Si otra conexión la cambió, no se pisa: se revierte la venta.
    private static async Task MarcarVendidaAsync(Reserva reserva, Guid idPago, MySqlConnection conexion,
        MySqlTransaction transaccion)
    {
        await using MySqlCommand comando = new(
            "UPDATE reservas SET estado = @vendida, ultima_actualizacion = @ultimaActualizacion, " +
            "id_pago_en_curso = NULL WHERE id = @id AND estado = @confirmada AND id_pago_en_curso = @idPago",
            conexion, transaccion);
        comando.Parameters.AddWithValue("@vendida", nameof(EstadoDeReserva.Vendida));
        comando.Parameters.AddWithValue("@confirmada", nameof(EstadoDeReserva.Confirmada));
        comando.Parameters.AddWithValue("@ultimaActualizacion", reserva.UltimaActualizacion);
        comando.Parameters.AddWithValue("@id", reserva.Id.ToString());
        comando.Parameters.AddWithValue("@idPago", idPago.ToString());
        if (await comando.ExecuteNonQueryAsync() != 1)
        {
            throw new InvalidOperationException(
                $"La reserva {reserva.Id} ya no está confirmada con el pago {idPago}; no se registra la venta");
        }
    }

    private static Venta Leer(MySqlDataReader lector)
    {
        return Venta.Restaurar(
            lector.GetGuid(0),
            lector.GetGuid(1),
            lector.GetGuid(2),
            lector.GetString(3),
            lector.GetString(4),
            lector.GetDecimal(5),
            lector.GetDateTime(6));
    }
}
