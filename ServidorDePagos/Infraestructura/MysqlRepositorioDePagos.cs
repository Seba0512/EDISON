using MySqlConnector;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Infraestructura;

internal sealed class MysqlRepositorioDePagos : IRepositorioDePagos
{
    private const string Columnas =
        "id, id_reserva, usuario, modelo, importe, tarjeta_ultimos4, estado, motivo_rechazo, url_webhook, creado, procesado";

    // La fecha de notificación vive en notificaciones_pendientes: se trae con un LEFT JOIN porque
    // solo los acreditados tienen fila.
    private const string Lectura =
        "SELECT p.id, p.id_reserva, p.usuario, p.modelo, p.importe, p.tarjeta_ultimos4, p.estado, " +
        "p.motivo_rechazo, p.url_webhook, p.creado, p.procesado, n.enviado " +
        "FROM pagos p LEFT JOIN notificaciones_pendientes n ON n.id_pago = p.id";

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
            $"INSERT INTO pagos ({Columnas}) VALUES (@id, @idReserva, @usuario, @modelo, @importe, " +
            "@tarjetaUltimos4, @estado, @motivoRechazo, @urlWebhook, @creado, @procesado)",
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
            "WHERE p.id = @valor", idPago.ToString(), token);
        return encontrados.Count == 0 ? null : encontrados[0];
    }

    public Task<IReadOnlyList<Pago>> ListarDeReservaAsync(
        Guid idReserva, CancellationToken token = default)
        => ListarAsync("WHERE p.id_reserva = @valor ORDER BY p.creado", idReserva.ToString(), token);

    public Task<IReadOnlyList<Pago>> ListarDeUsuarioAsync(
        string usuario, CancellationToken token = default)
        => ListarAsync("WHERE p.usuario = @valor ORDER BY p.creado DESC", usuario.Trim(), token);

    public async Task<IReadOnlyList<Guid>> ListarPendientesAsync(CancellationToken token = default)
    {
        IReadOnlyList<Pago> pendientes = await ListarAsync(
            "WHERE p.estado = @valor ORDER BY p.creado", nameof(EstadoDePago.Pendiente), token);
        return pendientes.Select(pago => pago.Id).ToList();
    }

    // El WHERE con estado Pendiente hace que solo la primera resolución quede guardada. Un
    // acreditado deja su aviso al servidor principal en la misma transacción (SGP4): no puede
    // quedar acreditado sin aviso ni con un aviso de un pago que no se acreditó.
    public async Task GuardarResolucionAsync(Pago pago, CancellationToken token = default)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(token);
        await ActualizarEstadoAsync(pago, conexion, transaccion, token);
        if (pago.EstaAcreditado)
        {
            await CrearNotificacionAsync(pago, conexion, transaccion, token);
        }

        await transaccion.CommitAsync(token);
    }

    private static async Task ActualizarEstadoAsync(Pago pago, MySqlConnection conexion,
        MySqlTransaction transaccion, CancellationToken token)
    {
        await using MySqlCommand comando = new(
            "UPDATE pagos SET estado = @estado, motivo_rechazo = @motivoRechazo, " +
            "procesado = @procesado WHERE id = @id AND estado = @pendiente",
            conexion, transaccion);
        CargarParametros(comando, pago.TomarLectura());
        comando.Parameters.AddWithValue("@pendiente", nameof(EstadoDePago.Pendiente));
        if (await comando.ExecuteNonQueryAsync(token) == 0)
        {
            throw new DominioException($"El pago {pago.Id} no existe o ya estaba resuelto");
        }
    }

    private static async Task CrearNotificacionAsync(Pago pago, MySqlConnection conexion,
        MySqlTransaction transaccion, CancellationToken token)
    {
        await using MySqlCommand comando = new(
            "INSERT INTO notificaciones_pendientes (id_pago, intentos, proximo_envio) " +
            "VALUES (@id, 0, @procesado)", conexion, transaccion);
        comando.Parameters.AddWithValue("@id", pago.Id.ToString());
        comando.Parameters.AddWithValue("@procesado", pago.Procesado);
        await comando.ExecuteNonQueryAsync(token);
    }

    private async Task<IReadOnlyList<Pago>> ListarAsync(
        string condicion, string valor, CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new($"{Lectura} {condicion}", conexion);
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
        comando.Parameters.AddWithValue("@usuario", pago.Usuario);
        comando.Parameters.AddWithValue("@modelo", pago.Modelo);
        comando.Parameters.AddWithValue("@importe", pago.Importe);
        comando.Parameters.AddWithValue("@tarjetaUltimos4", pago.TarjetaUltimos4);
        comando.Parameters.AddWithValue("@estado", pago.Estado.ToString());
        comando.Parameters.AddWithValue("@motivoRechazo", pago.MotivoDeRechazo);
        comando.Parameters.AddWithValue("@urlWebhook", pago.UrlWebhook);
        comando.Parameters.AddWithValue("@creado", pago.Creado);
        comando.Parameters.AddWithValue("@procesado", pago.Procesado);
    }

    private static Pago Leer(MySqlDataReader lector)
    {
        return Pago.Restaurar(new LecturaDePago(
            lector.GetGuid(0),
            lector.GetGuid(1),
            lector.GetString(2),
            lector.GetString(3),
            lector.GetDecimal(4),
            lector.GetString(5),
            Enum.Parse<EstadoDePago>(lector.GetString(6)),
            lector.IsDBNull(7) ? null : lector.GetString(7),
            lector.IsDBNull(8) ? null : lector.GetString(8),
            lector.GetDateTime(9),
            lector.IsDBNull(10) ? null : lector.GetDateTime(10),
            lector.IsDBNull(11) ? null : lector.GetDateTime(11)));
    }
}
