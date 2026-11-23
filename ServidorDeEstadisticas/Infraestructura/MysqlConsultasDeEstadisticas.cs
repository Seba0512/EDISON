using MySqlConnector;
using ServidorDeEstadisticas.Dominio;

namespace ServidorDeEstadisticas.Infraestructura;

// Consultas de lectura sobre la base de estadísticas. Las generales salen del detalle de ventas,
// que es lo que permite filtrar por período y por modelo (CA2).
internal sealed class MysqlConsultasDeEstadisticas : IConsultasDeEstadisticas
{
    private const string ConsultaDeModelo =
        "SELECT modelo, reservas_confirmadas, reservas_canceladas, ventas, facturado, eliminado, " +
        "actualizada FROM modelos WHERE modelo = @modelo";

    private const string ConsultaDeNombres =
        "SELECT modelo FROM modelos WHERE NOT eliminado ORDER BY modelo";

    // Un grupo por modelo: son pocos (uno por modelo del catálogo), así que los totales y el
    // ranking se calculan del mismo resultado y siempre coinciden entre sí.
    private const string ConsultaDeVentasPorModelo =
        "SELECT modelo, COUNT(*) AS ventas, SUM(importe) AS facturado FROM ventas " +
        "WHERE (@desde IS NULL OR fecha >= @desde) AND (@hasta IS NULL OR fecha < @hasta) " +
        "AND (@patron IS NULL OR modelo LIKE @patron) " +
        "GROUP BY modelo ORDER BY ventas DESC, facturado DESC, modelo";

    private readonly FabricaDeConexionesMysql _conexiones;

    public MysqlConsultasDeEstadisticas(FabricaDeConexionesMysql conexiones)
    {
        _conexiones = conexiones;
    }

    public async Task<DatosDeEstadistica> ObtenerAsync(string modelo, CancellationToken token)
    {
        string nombre = EstadisticaDeModelo.NombreValidado(modelo);
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(ConsultaDeModelo, conexion);
        consulta.Parameters.AddWithValue("@modelo", nombre);
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        return await lector.ReadAsync(token)
            ? new DatosDeEstadistica(lector.GetString(0), lector.GetInt32(1), lector.GetInt32(2),
                lector.GetInt32(3), lector.GetDecimal(4), lector.GetBoolean(5),
                FechaUtc.Normalizar(lector.GetDateTime(6)))
            : DatosDeEstadistica.SinMovimientos(nombre);
    }

    public async Task<IReadOnlyList<string>> ListarModelosAsync(CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(ConsultaDeNombres, conexion);
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        List<string> modelos = new();
        while (await lector.ReadAsync(token))
        {
            modelos.Add(lector.GetString(0));
        }

        return modelos;
    }

    public async Task<ResumenGeneral> ObtenerGeneralesAsync(FiltroDeGenerales filtro, CancellationToken token)
    {
        IReadOnlyList<PuestoDeRanking> grupos = await LeerVentasPorModeloAsync(filtro, token);
        return new ResumenGeneral(
            grupos.Sum(grupo => grupo.Ventas),
            grupos.Sum(grupo => grupo.Facturado),
            grupos.Take(filtro.Top).ToList());
    }

    private async Task<IReadOnlyList<PuestoDeRanking>> LeerVentasPorModeloAsync(FiltroDeGenerales filtro,
        CancellationToken token)
    {
        await using MySqlConnection conexion = await _conexiones.AbrirAsync(token);
        await using MySqlCommand consulta = new(ConsultaDeVentasPorModelo, conexion);
        consulta.Parameters.AddWithValue("@desde", filtro.Desde);
        consulta.Parameters.AddWithValue("@hasta", filtro.Hasta);
        consulta.Parameters.AddWithValue("@patron", Patron(filtro.Texto));
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync(token);
        List<PuestoDeRanking> grupos = new();
        while (await lector.ReadAsync(token))
        {
            grupos.Add(new PuestoDeRanking(grupos.Count + 1, lector.GetString(0),
                lector.GetInt32(1), lector.GetDecimal(2)));
        }

        return grupos;
    }

    // "Contiene el texto", tomando % y _ como caracteres comunes y no como comodines de LIKE.
    private static string? Patron(string? texto)
    {
        if (texto is null)
        {
            return null;
        }

        string literal = texto.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        return $"%{literal}%";
    }
}
