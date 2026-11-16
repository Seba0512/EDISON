using Contratos.Eventos;
using Contratos.Mensajeria;
using MySqlConnector;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using ServidorDeEstadisticas.Infraestructura;
using static ServidorDeEstadisticas.Tests.Verificaciones;

namespace ServidorDeEstadisticas.Tests;

// Almacén contra la base real creada con db/03-estadisticas.sql, con el usuario de la aplicación
// (así también se prueba el GRANT). Cada prueba usa modelos propios y borra todo al terminar.
internal static class AlmacenMysqlTests
{
    private const string Prefijo = "prueba_";
    private static readonly DateTime Ahora = new(2026, 11, 16, 15, 4, 5, 123, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos(string cadenaDeConexion)
    {
        FabricaDeConexionesMysql conexiones = new(cadenaDeConexion);
        yield return new("M01 la proyección persiste las cifras, la venta y la fecha en UTC",
            () => Limpiando(conexiones, contexto => Persistencia(contexto)));
        yield return new("M02 un evento o una venta repetidos no cuentan dos veces en la base",
            () => Limpiando(conexiones, contexto => Repetidos(contexto)));
        yield return new("M03 una proyección sin confirmar no deja nada guardado",
            () => Limpiando(conexiones, contexto => SinConfirmar(contexto)));
        yield return new("M04 el nombre del modelo no distingue mayúsculas",
            () => Limpiando(conexiones, contexto => Mayusculas(contexto)));
    }

    private sealed class Contexto
    {
        public Contexto(FabricaDeConexionesMysql conexiones)
        {
            Conexiones = conexiones;
            Almacen = new MysqlAlmacenDeEstadisticas(conexiones);
            Proyeccion = new ProyeccionDeEventos(Almacen);
        }

        public FabricaDeConexionesMysql Conexiones { get; }
        public MysqlAlmacenDeEstadisticas Almacen { get; }
        public ProyeccionDeEventos Proyeccion { get; }
        public List<Guid> Eventos { get; } = new();
        public string Modelo { get; } = Prefijo + Guid.NewGuid().ToString("N")[..12];

        public async Task ProyectarAsync(EventoRecibido evento)
        {
            Eventos.Add(evento.Id);
            await Proyeccion.ProyectarAsync(evento, default);
        }

        public async Task<DatosDeEstadistica> LeerAsync(string modelo)
        {
            await using IProyeccionEnCurso lectura = await Almacen.IniciarAsync(default);
            return (await lectura.ObtenerParaActualizarAsync(modelo, default)).TomarDatos();
        }
    }

    private static async Task Persistencia(Contexto contexto)
    {
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", contexto.Modelo, 52000m, Ahora)));
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.ReservaCancelada,
            new ReservaCancelada(Guid.NewGuid(), "juan", contexto.Modelo, true, Ahora)));
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.VentaRegistrada,
            ProyeccionDeEventosTests.Venta(contexto.Modelo, 52000.75m) with { Fecha = Ahora }));
        DatosDeEstadistica cifras = await contexto.LeerAsync(contexto.Modelo);
        Exigir(cifras is { ReservasConfirmadas: 1, ReservasCanceladas: 1, Ventas: 1, Facturado: 52000.75m },
            $"Cifras inesperadas: {cifras}");
        Exigir(cifras.Actualizada == Ahora && cifras.Actualizada.Kind == DateTimeKind.Utc,
            $"La fecha vuelve igual y en UTC: {cifras.Actualizada:O}");
        Exigir(await ContarAsync(contexto, "ventas") == 1, "Guarda el detalle de la venta");
    }

    private static async Task Repetidos(Contexto contexto)
    {
        EventoRecibido confirmada = ProyeccionDeEventosTests.Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", contexto.Modelo, 1m, Ahora));
        await contexto.ProyectarAsync(confirmada);
        await contexto.ProyectarAsync(confirmada);
        VentaRegistrada venta = ProyeccionDeEventosTests.Venta(contexto.Modelo, 1000m);
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.VentaRegistrada, venta));
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.VentaRegistrada, venta));
        DatosDeEstadistica cifras = await contexto.LeerAsync(contexto.Modelo);
        Exigir(cifras is { ReservasConfirmadas: 1, Ventas: 1, Facturado: 1000m }, $"Cifras inesperadas: {cifras}");
    }

    private static async Task SinConfirmar(Contexto contexto)
    {
        Guid evento = Guid.NewGuid();
        contexto.Eventos.Add(evento);
        await using (IProyeccionEnCurso proyeccion = await contexto.Almacen.IniciarAsync(default))
        {
            Exigir(await proyeccion.RegistrarEventoAsync(evento, default), "El evento es nuevo");
            EstadisticaDeModelo estadistica = await proyeccion.ObtenerParaActualizarAsync(contexto.Modelo, default);
            estadistica.AplicarConfirmacion(Ahora);
            await proyeccion.GuardarAsync(estadistica, default);
        }

        await using IProyeccionEnCurso otra = await contexto.Almacen.IniciarAsync(default);
        Exigir(await otra.RegistrarEventoAsync(evento, default), "Sin confirmar, el evento no quedó registrado");
        Exigir(await ContarAsync(contexto, "modelos") == 0, "Sin confirmar, el modelo no quedó guardado");
    }

    private static async Task Mayusculas(Contexto contexto)
    {
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", contexto.Modelo, 1m, Ahora)));
        await contexto.ProyectarAsync(ProyeccionDeEventosTests.Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", contexto.Modelo.ToUpperInvariant(), 1m, Ahora)));
        DatosDeEstadistica cifras = await contexto.LeerAsync(contexto.Modelo);
        Exigir(cifras.ReservasConfirmadas == 2 && cifras.Modelo == contexto.Modelo,
            $"Las dos confirmaciones son del mismo modelo: {cifras}");
        Exigir(await ContarAsync(contexto, "modelos") == 1, "Hay una sola fila para el modelo");
    }

    private static async Task<long> ContarAsync(Contexto contexto, string tabla)
    {
        await using MySqlConnection conexion = await contexto.Conexiones.AbrirAsync(default);
        await using MySqlCommand consulta = new($"SELECT COUNT(*) FROM {tabla} WHERE modelo = @modelo", conexion);
        consulta.Parameters.AddWithValue("@modelo", contexto.Modelo);
        return Convert.ToInt64(await consulta.ExecuteScalarAsync());
    }

    private static async Task Limpiando(FabricaDeConexionesMysql conexiones, Func<Contexto, Task> prueba)
    {
        Contexto contexto = new(conexiones);
        try
        {
            await prueba(contexto);
        }
        finally
        {
            await BorrarAsync(contexto);
        }
    }

    private static async Task BorrarAsync(Contexto contexto)
    {
        await using MySqlConnection conexion = await contexto.Conexiones.AbrirAsync(default);
        foreach (string tabla in new[] { "ventas", "modelos" })
        {
            await using MySqlCommand borrar = new($"DELETE FROM {tabla} WHERE modelo = @modelo", conexion);
            borrar.Parameters.AddWithValue("@modelo", contexto.Modelo);
            await borrar.ExecuteNonQueryAsync();
        }

        foreach (Guid evento in contexto.Eventos)
        {
            await using MySqlCommand borrar = new("DELETE FROM eventos_procesados WHERE id_evento = @id", conexion);
            borrar.Parameters.AddWithValue("@id", evento.ToString("D"));
            await borrar.ExecuteNonQueryAsync();
        }
    }
}
