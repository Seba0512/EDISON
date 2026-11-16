using System.Text;
using System.Text.Json;
using Contratos.Eventos;
using Contratos.Mensajeria;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using static ServidorDeEstadisticas.Tests.Verificaciones;

namespace ServidorDeEstadisticas.Tests;

// La proyección traduce cada routing key en cifras y es idempotente (§7.2, §10.3).
internal static class ProyeccionDeEventosTests
{
    private static readonly DateTime Ahora = new(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("P01 cada evento del contrato actualiza las cifras de su modelo", TodosLosEventos);
        yield return new("P02 el mismo evento reentregado no cuenta dos veces", EventoRepetido);
        yield return new("P03 una venta en dos eventos distintos factura una sola vez", VentaRepetida);
        yield return new("P04 solo reconoce las routing keys del contrato", RutasReconocidas);
        yield return new("P05 un cuerpo inválido es envenenado y no guarda nada", CuerpoInvalido);
        yield return new("P06 un modelo vacío es envenenado y no guarda nada", ModeloVacio);
        yield return new("P07 nombres con otras mayúsculas son el mismo modelo", MismoModelo);
    }

    public static EventoRecibido Evento<TEvento>(string ruta, TEvento cuerpo)
        => new(Guid.NewGuid(), ruta, FormatoDeEvento.Serializar(cuerpo));

    public static VentaRegistrada Venta(string modelo, decimal importe, Guid? idVenta = null)
        => new(idVenta ?? Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "juan", modelo, "SUV",
            importe, Ahora, null);

    private static async Task TodosLosEventos()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.ModeloActualizado,
            new ModeloActualizado("Model Y", 52000m, 10, 10, Ahora)), default);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", "Model Y", 52000m, Ahora)), default);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.ReservaCancelada,
            new ReservaCancelada(Guid.NewGuid(), "ana", "Model Y", true, Ahora)), default);
        IReadOnlyList<DatosDeEstadistica> cambios = await proyeccion.ProyectarAsync(
            Evento(RutasDeEventos.VentaRegistrada, Venta("Model Y", 52000m)), default);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.ModeloEliminado,
            new ModeloEliminado("Model Y", Ahora.AddMinutes(1))), default);

        DatosDeEstadistica cifras = almacen.Modelos["Model Y"];
        Exigir(cambios.Single().Ventas == 1, "Devuelve las cifras que cambiaron");
        Exigir(cifras is { ReservasConfirmadas: 1, ReservasCanceladas: 1, Ventas: 1, Facturado: 52000m, Eliminado: true },
            $"Cifras inesperadas: {cifras}");
        Exigir(almacen.Ventas.Count == 1 && almacen.Eventos.Count == 5, "Guarda la venta y los cinco eventos");
    }

    private static async Task EventoRepetido()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        EventoRecibido confirmada = Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", "Model 3", 45000m, Ahora));
        await proyeccion.ProyectarAsync(confirmada, default);
        IReadOnlyList<DatosDeEstadistica> repetido = await proyeccion.ProyectarAsync(confirmada, default);
        Exigir(repetido.Count == 0, "El repetido no devuelve cambios");
        Exigir(almacen.Modelos["Model 3"].ReservasConfirmadas == 1, "El repetido no suma");
        Exigir(almacen.Confirmaciones == 1, "El repetido no confirma una unidad de trabajo");
    }

    private static async Task VentaRepetida()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        VentaRegistrada venta = Venta("Model S", 80000m);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.VentaRegistrada, venta), default);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.VentaRegistrada, venta), default);
        DatosDeEstadistica cifras = almacen.Modelos["Model S"];
        Exigir(cifras.Ventas == 1 && cifras.Facturado == 80000m, $"La venta se cuenta una vez: {cifras}");
    }

    private static Task RutasReconocidas()
    {
        ProyeccionDeEventos proyeccion = new(new AlmacenEnMemoria());
        string[] contrato =
        {
            RutasDeEventos.ReservaConfirmada, RutasDeEventos.ReservaCancelada, RutasDeEventos.VentaRegistrada,
            RutasDeEventos.ModeloActualizado, RutasDeEventos.ModeloEliminado
        };
        Exigir(contrato.All(proyeccion.Reconoce), "Reconoce todos los eventos del contrato");
        Exigir(!proyeccion.Reconoce("modelo.imagen") && !proyeccion.Reconoce("reserva.creada"),
            "Otros eventos no le interesan");
        return Task.CompletedTask;
    }

    private static async Task CuerpoInvalido()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        EventoRecibido roto = new(Guid.NewGuid(), RutasDeEventos.VentaRegistrada, Encoding.UTF8.GetBytes("{roto"));
        await ExcepcionAsync<JsonException>(() => proyeccion.ProyectarAsync(roto, default));
        Exigir(almacen.Confirmaciones == 0 && almacen.Eventos.Count == 0, "Un envenenado no deja nada guardado");
    }

    private static async Task ModeloVacio()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        EventoRecibido sinModelo = Evento(RutasDeEventos.ReservaConfirmada,
            new ReservaConfirmada(Guid.NewGuid(), "juan", " ", 1m, Ahora));
        await ExcepcionAsync<EstadisticaInvalidaException>(() => proyeccion.ProyectarAsync(sinModelo, default));
        Exigir(almacen.Confirmaciones == 0, "Un modelo vacío no deja nada guardado");
    }

    private static async Task MismoModelo()
    {
        AlmacenEnMemoria almacen = new();
        ProyeccionDeEventos proyeccion = new(almacen);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.VentaRegistrada, Venta("Model Y", 1000m)), default);
        await proyeccion.ProyectarAsync(Evento(RutasDeEventos.VentaRegistrada, Venta("model y", 2000m)), default);
        Exigir(almacen.Modelos.Count == 1 && almacen.Modelos["Model Y"].Ventas == 2,
            "Las dos ventas son del mismo modelo");
    }

    private static async Task ExcepcionAsync<TExcepcion>(Func<Task> accion) where TExcepcion : Exception
    {
        try
        {
            await accion();
        }
        catch (TExcepcion)
        {
            return;
        }

        throw new InvalidOperationException($"Se esperaba {typeof(TExcepcion).Name}");
    }
}
