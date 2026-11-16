using MySqlConnector;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Persistencia;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// Repositorio contra la base real creada con db/02-pagos.sql, con el usuario de la aplicación
// (así también se prueba el GRANT). Cada prueba usa compradores propios y los borra al terminar.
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
        yield return new("M05 listados por reserva, comprador y pendientes",
            () => Limpiando(conexiones, () => Listados(repositorio)));
    }

    private static async Task GuardarYBuscar(MysqlRepositorioDePagos repositorio)
    {
        Pago pago = Nuevo(Guid.NewGuid(), "4111 1111 1111 1234");
        await repositorio.AgregarAsync(pago);
        Pago? leido = await repositorio.BuscarAsync(pago.Id);
        Exigir(leido is not null, "El pago guardado debe encontrarse");
        Exigir(Comparable(leido!.TomarLectura()) == Comparable(pago.TomarLectura()),
            "Lo leído debe coincidir con lo guardado");
        Exigir(MismoMilisegundo(leido.FechaDeRegistro, pago.FechaDeRegistro),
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
        Pago rechazado = Nuevo(Guid.NewGuid(), "4111 1111 1111 0000");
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
        string comprador = PrefijoDePrueba + Guid.NewGuid().ToString("N")[..8];
        Guid reserva = Guid.NewGuid();
        Pago rechazado = Nuevo(reserva, "4111 1111 1111 0000", comprador);
        await repositorio.AgregarAsync(rechazado);
        rechazado.Resolver(new AprobacionPorTarjeta());
        await repositorio.GuardarResolucionAsync(rechazado);
        Pago pendiente = Nuevo(reserva, comprador: comprador);
        await repositorio.AgregarAsync(pendiente);

        IReadOnlyList<Pago> deReserva = await repositorio.ListarDeReservaAsync(reserva);
        Exigir(deReserva.Select(p => p.Id).SequenceEqual(new[] { rechazado.Id, pendiente.Id }),
            "Los pagos de la reserva van del más viejo al más nuevo");
        IReadOnlyList<Pago> delComprador = await repositorio.ListarDeCompradorAsync(comprador.ToUpperInvariant());
        Exigir(delComprador.Select(p => p.Id).SequenceEqual(new[] { pendiente.Id, rechazado.Id }),
            "Los pagos del comprador van del más nuevo al más viejo, sin distinguir mayúsculas");
        IReadOnlyList<Guid> pendientes = await repositorio.ListarPendientesAsync();
        Exigir(pendientes.Contains(pendiente.Id) && !pendientes.Contains(rechazado.Id),
            "Solo se listan los pendientes");
    }

    private static Pago Nuevo(Guid reserva, string tarjeta = "4111 1111 1111 1111", string? comprador = null)
    {
        Pago pago = Pago.Registrar(Guid.NewGuid(),
            new ReservaAPagar(reserva, comprador ?? PrefijoDePrueba + "comprador", 2500.75m),
            TarjetaTests.Valida(tarjeta));
        return pago;
    }

    // DATETIME(3) redondea a milisegundos: la fecha se compara aparte, con esa tolerancia.
    private static LecturaDePago Comparable(LecturaDePago pago)
    {
        return pago with { FechaDeRegistro = default };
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
                $"DELETE FROM pagos WHERE comprador LIKE '{PrefijoDePrueba}%'", conexion);
            await borrar.ExecuteNonQueryAsync();
        }
    }
}
