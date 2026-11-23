using Contratos.Eventos;
using Contratos.Mensajeria;
using MySqlConnector;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using ServidorDeEstadisticas.Infraestructura;
using static ServidorDeEstadisticas.Tests.Verificaciones;

namespace ServidorDeEstadisticas.Tests;

// Consultas de lectura contra la base real (SEC2, CA2). Los datos se cargan proyectando eventos,
// igual que en producción, con modelos de prueba que comparten un prefijo único: el filtro de
// texto por ese prefijo deja afuera cualquier otro dato de la base. Todo se borra al terminar.
internal static class ConsultasMysqlTests
{
    private static readonly DateTime Lunes = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos(string cadenaDeConexion)
    {
        FabricaDeConexionesMysql conexiones = new(cadenaDeConexion);
        yield return new("Q01 generales: totales del conjunto y ranking por ventas y facturado",
            () => ConDatos(conexiones, Ranking));
        yield return new("Q02 generales: el período incluye desde y excluye hasta",
            () => ConDatos(conexiones, Periodo));
        yield return new("Q03 generales: el texto toma % y _ como caracteres, no comodines",
            () => ConDatos(conexiones, TextoLiteral));
        yield return new("Q04 un modelo dado de baja no se lista pero conserva sus cifras",
            () => ConDatos(conexiones, Bajas));
    }

    private sealed class Datos
    {
        public Datos(FabricaDeConexionesMysql conexiones)
        {
            Conexiones = conexiones;
            Consultas = new MysqlConsultasDeEstadisticas(conexiones);
            Proyeccion = new ProyeccionDeEventos(new MysqlAlmacenDeEstadisticas(conexiones));
        }

        public FabricaDeConexionesMysql Conexiones { get; }
        public MysqlConsultasDeEstadisticas Consultas { get; }
        public ProyeccionDeEventos Proyeccion { get; }
        public string Prefijo { get; } = "q" + Guid.NewGuid().ToString("N")[..10] + "_";
        public List<Guid> Eventos { get; } = new();

        public string Modelo(string sufijo) => Prefijo + sufijo;

        public async Task VenderAsync(string sufijo, decimal importe, DateTime fecha)
        {
            VentaRegistrada venta = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "juan",
                Modelo(sufijo), "", importe, fecha, null);
            await ProyectarAsync(RutasDeEventos.VentaRegistrada, venta);
        }

        public async Task ProyectarAsync<TEvento>(string ruta, TEvento cuerpo)
        {
            EventoRecibido evento = ProyeccionDeEventosTests.Evento(ruta, cuerpo);
            Eventos.Add(evento.Id);
            await Proyeccion.ProyectarAsync(evento, default);
        }

        public Task<ResumenGeneral> GeneralesAsync(DateTime? desde = null, DateTime? hasta = null,
            string? texto = null, int? top = null)
            => Consultas.ObtenerGeneralesAsync(FiltroDeGenerales.Crear(desde, hasta, texto ?? Prefijo, top), default);
    }

    private static async Task Ranking(Datos datos)
    {
        await datos.VenderAsync("a", 1000m, Lunes);
        await datos.VenderAsync("b", 3000m, Lunes);
        await datos.VenderAsync("b", 3000m, Lunes);
        await datos.VenderAsync("c", 9000m, Lunes);
        await datos.VenderAsync("d", 500m, Lunes);
        await datos.VenderAsync("d", 600m, Lunes);
        ResumenGeneral resumen = await datos.GeneralesAsync(top: 2);
        Exigir(resumen.TotalVentas == 6 && resumen.Facturacion == 17100m,
            $"Los totales cubren todo el conjunto, no solo el top: {resumen.TotalVentas} / {resumen.Facturacion}");
        string ranking = string.Join(",", resumen.Ranking.Select(puesto => $"{puesto.Puesto}:{puesto.Modelo[^1]}"));
        Exigir(ranking == "1:b,2:d", $"Gana más ventas y desempata el facturado: {ranking}");
        Exigir(resumen.Ranking[0] is { Ventas: 2, Facturado: 6000m }, "Cifras del primer puesto");
    }

    private static async Task Periodo(Datos datos)
    {
        await datos.VenderAsync("a", 100m, Lunes);
        await datos.VenderAsync("a", 200m, Lunes.AddDays(1));
        await datos.VenderAsync("a", 400m, Lunes.AddDays(2));
        ResumenGeneral martes = await datos.GeneralesAsync(Lunes.AddDays(1), Lunes.AddDays(2));
        Exigir(martes.TotalVentas == 1 && martes.Facturacion == 200m, "Desde incluido, hasta excluido");
        ResumenGeneral desdeMartes = await datos.GeneralesAsync(desde: Lunes.AddDays(1));
        Exigir(desdeMartes.Facturacion == 600m, "Solo desde");
        ResumenGeneral hastaMartes = await datos.GeneralesAsync(hasta: Lunes.AddDays(1));
        Exigir(hastaMartes.Facturacion == 100m, "Solo hasta");
    }

    private static async Task TextoLiteral(Datos datos)
    {
        await datos.VenderAsync("50%", 100m, Lunes);
        await datos.VenderAsync("50x", 100m, Lunes);
        await datos.VenderAsync("a_b", 100m, Lunes);
        await datos.VenderAsync("axb", 100m, Lunes);
        ResumenGeneral porcentaje = await datos.GeneralesAsync(texto: datos.Modelo("50%"));
        ResumenGeneral guion = await datos.GeneralesAsync(texto: datos.Modelo("a_b"));
        Exigir(porcentaje.TotalVentas == 1 && guion.TotalVentas == 1, "% y _ se buscan literalmente");
        ResumenGeneral mayusculas = await datos.GeneralesAsync(texto: datos.Prefijo.ToUpperInvariant() + "AX");
        Exigir(mayusculas.TotalVentas == 1, "El texto no distingue mayúsculas");
    }

    private static async Task Bajas(Datos datos)
    {
        await datos.VenderAsync("vigente", 100m, Lunes);
        await datos.VenderAsync("baja", 200m, Lunes);
        await datos.ProyectarAsync(RutasDeEventos.ModeloEliminado,
            new ModeloEliminado(datos.Modelo("baja"), Lunes.AddHours(1)));
        IReadOnlyList<string> listados = (await datos.Consultas.ListarModelosAsync(default))
            .Where(modelo => modelo.StartsWith(datos.Prefijo)).ToList();
        Exigir(listados.SequenceEqual(new[] { datos.Modelo("vigente") }), $"Solo los vigentes: {string.Join(",", listados)}");
        DatosDeEstadistica baja = await datos.Consultas.ObtenerAsync(datos.Modelo("baja"), default);
        Exigir(baja is { Ventas: 1, Facturado: 200m, Eliminado: true }, $"Conserva la historia: {baja}");
        Exigir((await datos.GeneralesAsync()).TotalVentas == 2, "Sus ventas siguen en las generales");
        DatosDeEstadistica nunca = await datos.Consultas.ObtenerAsync(datos.Modelo("nunca"), default);
        Exigir(nunca is { Ventas: 0, ReservasConfirmadas: 0 }, "Un modelo sin movimientos está en cero");
    }

    private static async Task ConDatos(FabricaDeConexionesMysql conexiones, Func<Datos, Task> prueba)
    {
        Datos datos = new(conexiones);
        try
        {
            await prueba(datos);
        }
        finally
        {
            await BorrarAsync(datos);
        }
    }

    private static async Task BorrarAsync(Datos datos)
    {
        await using MySqlConnection conexion = await datos.Conexiones.AbrirAsync(default);
        foreach (string tabla in new[] { "ventas", "modelos" })
        {
            await using MySqlCommand borrar = new($"DELETE FROM {tabla} WHERE modelo LIKE @prefijo", conexion);
            borrar.Parameters.AddWithValue("@prefijo", datos.Prefijo.Replace("_", @"\_") + "%");
            await borrar.ExecuteNonQueryAsync();
        }

        foreach (Guid evento in datos.Eventos)
        {
            await using MySqlCommand borrar = new("DELETE FROM eventos_procesados WHERE id_evento = @id", conexion);
            borrar.Parameters.AddWithValue("@id", evento.ToString("D"));
            await borrar.ExecuteNonQueryAsync();
        }
    }
}
