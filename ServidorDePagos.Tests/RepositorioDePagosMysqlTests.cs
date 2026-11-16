using MySqlConnector;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// Repositorio contra la base real creada con db/02-pagos.sql, con el usuario de la aplicación
// (así también se prueba el GRANT). Cada prueba usa usuarios propios y los borra al terminar.
internal static class RepositorioDePagosMysqlTests
{
    private const string PrefijoDePrueba = "prueba_";

    public static IEnumerable<Prueba> Casos(string cadenaDeConexion)
    {
        FabricaDeConexionesMysql conexiones = new(cadenaDeConexion);
        MysqlRepositorioDePagos repositorio = new(conexiones);
        yield return new("M01 guardar y buscar devuelve el mismo pago",
            () => Limpiando(conexiones, () => GuardarYBuscar(repositorio)));
        yield return new("M02 una reserva no admite dos pagos vigentes",
            () => Limpiando(conexiones, () => DosPagosVigentes(repositorio)));
        yield return new("M03 un rechazo libera la reserva para otro pago",
            () => Limpiando(conexiones, () => RechazoLibera(repositorio)));
        yield return new("M04 la resolución se guarda una sola vez",
            () => Limpiando(conexiones, () => ResolucionUnica(repositorio)));
        yield return new("M05 listados por reserva, usuario y pendientes",
            () => Limpiando(conexiones, () => Listados(repositorio)));
        MysqlRepositorioDeNotificaciones notificaciones = new(conexiones);
        yield return new("M06 acreditar crea el aviso en la misma transacción; rechazar no",
            () => Limpiando(conexiones, () => AvisoAlAcreditar(repositorio, notificaciones)));
        yield return new("M07 reprogramar, descartar, enviar y reenviar un aviso",
            () => Limpiando(conexiones, () => CicloDelAviso(repositorio, notificaciones)));
    }

    private static async Task GuardarYBuscar(MysqlRepositorioDePagos repositorio)
    {
        Pago pago = Nuevo(Guid.NewGuid(), "4111111111111234");
        await repositorio.AgregarAsync(pago);
        Pago? leido = await repositorio.BuscarAsync(pago.Id);
        Exigir(leido is not null, "El pago guardado debe encontrarse");
        Exigir(Comparable(leido!.TomarLectura()) == Comparable(pago.TomarLectura()),
            "Lo leído debe coincidir con lo guardado");
        Exigir(MismoMilisegundo(leido.Creado, pago.Creado),
            "La fecha de registro vuelve igual y en UTC");
        Exigir(await repositorio.BuscarAsync(Guid.NewGuid()) is null, "Un id inexistente no se encuentra");
    }

    private static async Task DosPagosVigentes(MysqlRepositorioDePagos repositorio)
    {
        Guid reserva = Guid.NewGuid();
        await repositorio.AgregarAsync(Nuevo(reserva));
        await Excepcion<DominioException>(() => repositorio.AgregarAsync(Nuevo(reserva)));

        Pago acreditado = Nuevo(Guid.NewGuid());
        await repositorio.AgregarAsync(acreditado);
        acreditado.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(acreditado);
        await Excepcion<DominioException>(() => repositorio.AgregarAsync(Nuevo(acreditado.IdReserva)));
    }

    private static async Task RechazoLibera(MysqlRepositorioDePagos repositorio)
    {
        Pago rechazado = Nuevo(Guid.NewGuid(), "4111111111110000");
        await repositorio.AgregarAsync(rechazado);
        rechazado.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(rechazado);
        await repositorio.AgregarAsync(Nuevo(rechazado.IdReserva));
        Pago? leido = await repositorio.BuscarAsync(rechazado.Id);
        Exigir(leido!.Estado == EstadoDePago.Rechazado && leido.MotivoDeRechazo is not null,
            "El rechazo queda guardado con su motivo");
    }

    private static async Task ResolucionUnica(MysqlRepositorioDePagos repositorio)
    {
        Pago pago = Nuevo(Guid.NewGuid());
        await repositorio.AgregarAsync(pago);
        Pago copia = (await repositorio.BuscarAsync(pago.Id))!;
        pago.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(pago);
        copia.Resolver(new AprobacionPorTarjeta());
        await Excepcion<DominioException>(() => repositorio.GuardarResolucionAsync(copia));
    }

    private static async Task Listados(MysqlRepositorioDePagos repositorio)
    {
        string usuario = PrefijoDePrueba + Guid.NewGuid().ToString("N")[..8];
        Guid reserva = Guid.NewGuid();
        Pago rechazado = Nuevo(reserva, "4111111111110000", usuario);
        await repositorio.AgregarAsync(rechazado);
        rechazado.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(rechazado);
        Pago pendiente = Nuevo(reserva, usuario: usuario);
        await repositorio.AgregarAsync(pendiente);

        IReadOnlyList<Pago> deReserva = await repositorio.ListarDeReservaAsync(reserva);
        Exigir(deReserva.Select(p => p.Id).SequenceEqual(new[] { rechazado.Id, pendiente.Id }),
            "Los pagos de la reserva van del más viejo al más nuevo");
        IReadOnlyList<Pago> delUsuario = await repositorio.ListarDeUsuarioAsync(usuario.ToUpperInvariant());
        Exigir(delUsuario.Select(p => p.Id).SequenceEqual(new[] { pendiente.Id, rechazado.Id }),
            "Los pagos del usuario van del más nuevo al más viejo, sin distinguir mayúsculas");
        IReadOnlyList<Guid> pendientes = await repositorio.ListarPendientesAsync();
        Exigir(pendientes.Contains(pendiente.Id) && !pendientes.Contains(rechazado.Id),
            "Solo se listan los pendientes");
    }

    private static async Task AvisoAlAcreditar(MysqlRepositorioDePagos repositorio,
        MysqlRepositorioDeNotificaciones notificaciones)
    {
        Pago acreditado = await ResolverAsync(repositorio, "4111111111111111");
        Pago rechazado = await ResolverAsync(repositorio, "4111111111110000");

        IReadOnlyList<NotificacionPendiente> vencidas = await notificaciones.ListarVencidasAsync(DateTime.UtcNow.AddSeconds(1));
        Exigir(vencidas.Contains(new NotificacionPendiente(acreditado.Id, 0)), "El acreditado deja su aviso vencido");
        Exigir(vencidas.All(aviso => aviso.IdPago != rechazado.Id)
            && await notificaciones.BuscarPendienteAsync(rechazado.Id) is null, "El rechazado no tiene aviso");
        Exigir((await repositorio.BuscarAsync(acreditado.Id))!.Notificado is null, "Todavía no está notificado");
    }

    private static async Task CicloDelAviso(MysqlRepositorioDePagos repositorio,
        MysqlRepositorioDeNotificaciones notificaciones)
    {
        Pago pago = await ResolverAsync(repositorio, "4111111111111111");
        DateTime ahora = DateTime.UtcNow;
        await notificaciones.ReprogramarAsync(new NotificacionPendiente(pago.Id, 1), ahora.AddSeconds(30), new string('x', 400));
        Exigir(!(await notificaciones.ListarVencidasAsync(ahora.AddSeconds(1))).Any(aviso => aviso.IdPago == pago.Id)
            && (await notificaciones.ListarVencidasAsync(ahora.AddSeconds(31))).Contains(new NotificacionPendiente(pago.Id, 1)),
            "Reprogramado vence más tarde con su intento (y el error largo se recorta)");

        await notificaciones.DescartarAsync(pago.Id, "HTTP 401");
        Exigir(!(await notificaciones.ListarVencidasAsync(ahora.AddDays(1))).Any(aviso => aviso.IdPago == pago.Id)
            && await notificaciones.BuscarPendienteAsync(pago.Id) == new NotificacionPendiente(pago.Id, 2),
            "Descartado no vence nunca pero sigue pendiente para el reenvío manual");

        await notificaciones.MarcarEnviadaAsync(pago.Id, ahora);
        Pago notificado = (await repositorio.BuscarAsync(pago.Id))!;
        Exigir(notificado.Notificado is DateTime fecha && MismoMilisegundo(fecha, ahora)
            && await notificaciones.BuscarPendienteAsync(pago.Id) is null, "Enviado: el pago muestra cuándo");

        await notificaciones.ProgramarAhoraAsync(pago.Id, ahora);
        Exigir(await notificaciones.BuscarPendienteAsync(pago.Id) == new NotificacionPendiente(pago.Id, 0)
            && (await repositorio.BuscarAsync(pago.Id))!.Notificado is null, "El reenvío lo deja pendiente desde cero");
    }

    private static async Task<Pago> ResolverAsync(MysqlRepositorioDePagos repositorio, string tarjeta)
    {
        Pago pago = Nuevo(Guid.NewGuid(), tarjeta);
        await repositorio.AgregarAsync(pago);
        pago.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(pago);
        return pago;
    }

    private static Pago Nuevo(Guid reserva, string tarjeta = "4111111111111111", string? usuario = null)
    {
        return Pago.Registrar(Guid.NewGuid(),
            new ReservaAPagar(reserva, usuario ?? PrefijoDePrueba + "usuario", "Model Y", 2500.75m),
            new DatosDelPago(TarjetaTests.Valida(tarjeta), "http://web:8080/api/webhooks/prueba"));
    }

    // DATETIME(3) redondea a milisegundos: la fecha se compara aparte, con esa tolerancia.
    private static LecturaDePago Comparable(LecturaDePago pago)
    {
        return pago with { Creado = default };
    }

    private static bool MismoMilisegundo(DateTime una, DateTime otra)
    {
        return Math.Abs((una - otra).TotalMilliseconds) <= 1 && una.Kind == otra.Kind;
    }

    private static async Task Limpiando(FabricaDeConexionesMysql conexiones, Func<Task> prueba)
    {
        try
        {
            await prueba();
        }
        finally
        {
            await using MySqlConnection conexion = await conexiones.AbrirAsync();
            await using MySqlCommand borrar = new(
                "DELETE n FROM notificaciones_pendientes n JOIN pagos p ON p.id = n.id_pago " +
                $"WHERE p.usuario LIKE '{PrefijoDePrueba}%'; " +
                $"DELETE FROM pagos WHERE usuario LIKE '{PrefijoDePrueba}%'", conexion);
            await borrar.ExecuteNonQueryAsync();
        }
    }
}
