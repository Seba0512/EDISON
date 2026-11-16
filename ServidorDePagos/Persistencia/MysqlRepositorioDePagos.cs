using MySqlConnector;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Persistencia;

internal sealed class MysqlRepositorioDePagos : IRepositorioDePagos
{
    private const string Columnas =
        "id, id_reserva, comprador, importe, tarjeta_ultimos, estado, motivo_rechazo, fecha_registro, fecha_resolucion";

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlRepositorioDePagos(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    // La UNIQUE de reserva_vigente resuelve la carrera de dos pagos simultáneos: el segundo INSERT
    // falla aunque los dos hayan pasado las validaciones previas.
    public async Task AgregarAsync(Pago pago, CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand comando = new(
            $"INSERT INTO pagos ({Columnas}) VALUES (@id, @idReserva, @comprador, @importe, " +
            "@tarjetaUltimos, @estado, @motivoRechazo, @fechaRegistro, @fechaResolucion)",
            conexion);
        CargarParametros(comando, pago.TomarLectura());
        try
        {
            await comando.ExecuteNonQueryAsync(token);
        }
        catch (MySqlException excepcion) when (excepcion.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            throw new DominioException(
                "La reserva ya tiene un pago pendiente o acreditado", excepcion);
        }
    }

    public async Task<Pago?> BuscarAsync(Guid idPago, CancellationToken token = default)
    {
        IReadOnlyList<Pago> encontrados = await ListarAsync(
            "WHERE id = @valor", idPago.ToString(), token);
        return encontrados.Count == 0 ? null : encontrados[0];
    }

    public Task<IReadOnlyList<Pago>> ListarDeReservaAsync(
        Guid idReserva, CancellationToken token = default)
        => ListarAsync("WHERE id_reserva = @valor ORDER BY fecha_registro", idReserva.ToString(), token);

    public Task<IReadOnlyList<Pago>> ListarDeCompradorAsync(
        string comprador, CancellationToken token = default)
        => ListarAsync("WHERE comprador = @valor ORDER BY fecha_registro DESC", comprador.Trim(), token);

    public async Task<IReadOnlyList<Guid>> ListarPendientesAsync(CancellationToken token = default)
    {
        IReadOnlyList<Pago> pendientes = await ListarAsync(
            "WHERE estado = @valor ORDER BY fecha_registro", nameof(EstadoDePago.Pendiente), token);
        return pendientes.Select(pago => pago.Id).ToList();
    }

    // El WHERE con estado Pendiente hace que solo la primera resolución quede guardada.
    public async Task GuardarResolucionAsync(Pago pago, CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand comando = new(
            "UPDATE pagos SET estado = @estado, motivo_rechazo = @motivoRechazo, " +
            "fecha_resolucion = @fechaResolucion WHERE id = @id AND estado = @pendiente",
            conexion);
        CargarParametros(comando, pago.TomarLectura());
        comando.Parameters.AddWithValue("@pendiente", nameof(EstadoDePago.Pendiente));
        if (await comando.ExecuteNonQueryAsync(token) == 0)
        {
            throw new DominioException($"El pago {pago.Id} no existe o ya estaba resuelto");
        }
    }

    private async Task<IReadOnlyList<Pago>> ListarAsync(
        string condicion, string valor, CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new($"SELECT {Columnas} FROM pagos {condicion}", conexion);
        consulta.Parameters.AddWithValue("@valor", valor);
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        List<Pago> pagos = new();
        while (await lector.ReadAsync(token))
        {
            pagos.Add(Leer(lector));
        }

        return pagos;
    }

    private static void CargarParametros(MySqlCommand comando, LecturaDePago pago)
    {
        comando.Parameters.AddWithValue("@id", pago.Id.ToString());
        comando.Parameters.AddWithValue("@idReserva", pago.IdReserva.ToString());
        comando.Parameters.AddWithValue("@comprador", pago.Comprador);
        comando.Parameters.AddWithValue("@importe", pago.Importe);
        comando.Parameters.AddWithValue("@tarjetaUltimos", pago.UltimosDigitosDeTarjeta);
        comando.Parameters.AddWithValue("@estado", pago.Estado.ToString());
        comando.Parameters.AddWithValue("@motivoRechazo", pago.MotivoDeRechazo);
        comando.Parameters.AddWithValue("@fechaRegistro", pago.FechaDeRegistro);
        comando.Parameters.AddWithValue("@fechaResolucion", pago.FechaDeResolucion);
    }

    private static Pago Leer(MySqlDataReader lector)
    {
        return Pago.Restaurar(new LecturaDePago(
            lector.GetGuid(0),
            lector.GetGuid(1),
            lector.GetString(2),
            lector.GetDecimal(3),
            lector.GetString(4),
            Enum.Parse<EstadoDePago>(lector.GetString(5)),
            lector.IsDBNull(6) ? null : lector.GetString(6),
            lector.GetDateTime(7),
            lector.IsDBNull(8) ? null : lector.GetDateTime(8)));
    }
}
