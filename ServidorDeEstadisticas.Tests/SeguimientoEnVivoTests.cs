using Contratos.Estadisticas;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using ServidorDeEstadisticas.Grpc;
using static ServidorDeEstadisticas.Tests.Verificaciones;
using EstadisticaGrpc = Contratos.Estadisticas.EstadisticaDeModelo;

namespace ServidorDeEstadisticas.Tests;

// CA1 y CA2 desde el servicio gRPC: foto inicial, cambios en vivo, baja al cortar y filtros.
internal static class SeguimientoEnVivoTests
{
    private static readonly DateTime Hoy = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("G01 seguir un modelo manda la cifra actual y después cada cambio", FotoYCambios);
        yield return new("G02 solo llegan los cambios del modelo seguido, sin importar mayúsculas", SoloSuModelo);
        yield return new("G03 un aviso que la foto ya incluía no se reenvía", AvisoAtrasado);
        yield return new("G04 cuando el cliente corta, la suscripción se da de baja", CorteDelCliente);
        yield return new("G05 al apagar el servidor el stream termina sin error", CierreDelServidor);
        yield return new("G06 un suscriptor lento conserva las cifras más recientes", SuscriptorLento);
        yield return new("G07 generales sin filtros usa el ranking por defecto", GeneralesSinFiltros);
        yield return new("G08 generales con filtros los traduce y valida", GeneralesConFiltros);
        yield return new("G09 consulta de un modelo sin movimientos devuelve ceros", ModeloSinMovimientos);
        yield return new("G10 el interceptor traduce errores a InvalidArgument, Unavailable e Internal",
            Interceptor);
    }

    private static DatosDeEstadistica Cifras(string modelo, int confirmadas, int ventas, decimal facturado)
        => new(modelo, confirmadas, 0, ventas, facturado, false, Hoy);

    private static (EstadisticasGrpc Servicio, CentralDeSuscripciones Central, ConsultasEnMemoria Consultas) Armar()
    {
        CentralDeSuscripciones central = new();
        ConsultasEnMemoria consultas = new();
        return (new EstadisticasGrpc(consultas, central), central, consultas);
    }

    private static async Task<(Task Llamada, StreamDePrueba<EstadisticaGrpc> Salida, ContextoDePrueba Contexto)>
        SeguirAsync(EstadisticasGrpc servicio, CentralDeSuscripciones central, string modelo)
    {
        StreamDePrueba<EstadisticaGrpc> salida = new();
        ContextoDePrueba contexto = new();
        Task llamada = servicio.SeguirModelo(new ModeloConsultado { Modelo = modelo }, salida, contexto);
        if (llamada.IsFaulted)
        {
            await llamada;
        }

        await EsperarAsync(() => central.Cantidad > 0);
        return (llamada, salida, contexto);
    }

    private static async Task FotoYCambios()
    {
        var (servicio, central, consultas) = Armar();
        consultas.Modelos["Model Y"] = Cifras("Model Y", 3, 2, 104000m);
        var (llamada, salida, contexto) = await SeguirAsync(servicio, central, "Model Y");
        EstadisticaGrpc foto = await salida.LeerAsync();
        Exigir(foto is { ReservasConfirmadas: 3, VentasAcreditadas: 2, TotalFacturado: 104000 },
            $"La primera es la cifra actual: {foto}");
        central.Publicar(Cifras("Model Y", 3, 3, 156000m));
        EstadisticaGrpc cambio = await salida.LeerAsync();
        Exigir(cambio.VentasAcreditadas == 3 && cambio.TotalFacturado == 156000, $"Llega el cambio: {cambio}");
        Exigir(cambio.Actualizada == Timestamp.FromDateTime(Hoy), "La fecha viaja en UTC");
        contexto.CancelarDesdeElCliente();
        await TerminarCanceladaAsync(llamada);
    }

    private static async Task SoloSuModelo()
    {
        var (servicio, central, _) = Armar();
        var (llamada, salida, contexto) = await SeguirAsync(servicio, central, "Model Y");
        await salida.LeerAsync();
        central.Publicar(Cifras("Model 3", 1, 0, 0m));
        central.Publicar(Cifras("model y", 1, 0, 0m));
        EstadisticaGrpc cambio = await salida.LeerAsync();
        Exigir(cambio.ReservasConfirmadas == 1, "Llega el cambio del mismo modelo con otra capitalización");
        await Task.Delay(100);
        Exigir(!salida.HayPendientes, "El cambio de otro modelo no llega");
        contexto.CancelarDesdeElCliente();
        await TerminarCanceladaAsync(llamada);
    }

    private static async Task AvisoAtrasado()
    {
        var (servicio, central, consultas) = Armar();
        consultas.Modelos["Model S"] = Cifras("Model S", 2, 1, 80000m);
        var (llamada, salida, contexto) = await SeguirAsync(servicio, central, "Model S");
        await salida.LeerAsync();
        central.Publicar(Cifras("Model S", 1, 1, 80000m));
        central.Publicar(Cifras("Model S", 2, 1, 80000m));
        central.Publicar(Cifras("Model S", 2, 2, 160000m));
        EstadisticaGrpc siguiente = await salida.LeerAsync();
        Exigir(siguiente.VentasAcreditadas == 2, $"Solo se reenvía lo que avanza sobre la foto: {siguiente}");
        contexto.CancelarDesdeElCliente();
        await TerminarCanceladaAsync(llamada);
    }

    private static async Task CorteDelCliente()
    {
        var (servicio, central, _) = Armar();
        var (llamada, salida, contexto) = await SeguirAsync(servicio, central, "Model X");
        await salida.LeerAsync();
        contexto.CancelarDesdeElCliente();
        await TerminarCanceladaAsync(llamada);
        Exigir(central.Cantidad == 0, "La suscripción se quita al cortar");
    }

    private static async Task CierreDelServidor()
    {
        var (servicio, central, _) = Armar();
        var (llamada, salida, _) = await SeguirAsync(servicio, central, "Model X");
        await salida.LeerAsync();
        central.CerrarTodas();
        await llamada.WaitAsync(TimeSpan.FromSeconds(5));
        Exigir(central.Cantidad == 0, "La suscripción se quita al cerrar");
        CentralDeSuscripciones.Suscripcion tardia = central.Suscribir("Model X");
        Exigir(tardia.Cambios.Completion.IsCompleted, "Una suscripción posterior al cierre ya nace terminada");
    }

    private static async Task SuscriptorLento()
    {
        CentralDeSuscripciones central = new();
        using CentralDeSuscripciones.Suscripcion suscripcion = central.Suscribir("Model Y");
        for (int ventas = 1; ventas <= 25; ventas++)
        {
            central.Publicar(Cifras("Model Y", 0, ventas, ventas * 1000m));
        }

        List<DatosDeEstadistica> pendientes = new();
        while (suscripcion.Cambios.TryRead(out DatosDeEstadistica? cifras))
        {
            pendientes.Add(cifras);
        }

        Exigir(pendientes.Count == 10 && pendientes[^1].Ventas == 25,
            $"Conserva las diez más recientes: {pendientes.Count}, última {pendientes.LastOrDefault()?.Ventas}");
        await Task.CompletedTask;
    }

    private static async Task GeneralesSinFiltros()
    {
        var (servicio, _, consultas) = Armar();
        consultas.Resumen = new ResumenGeneral(3, 150000.4m,
            new[] { new PuestoDeRanking(1, "Model Y", 2, 100000m), new PuestoDeRanking(2, "Model 3", 1, 50000.4m) });
        EstadisticasGenerales generales = await servicio.ObtenerGenerales(new FiltroGeneral(), new ContextoDePrueba());
        FiltroDeGenerales filtro = consultas.UltimoFiltro!;
        Exigir(filtro is { Desde: null, Hasta: null, Texto: null, Top: FiltroDeGenerales.TopPorDefecto },
            "Sin campos opcionales no hay filtros");
        Exigir(generales.TotalVentas == 3 && generales.Facturacion == 150000, $"Totales: {generales}");
        Exigir(generales.Ranking.Select(puesto => puesto.Modelo).SequenceEqual(new[] { "Model Y", "Model 3" }),
            "Ranking en orden");
    }

    private static async Task GeneralesConFiltros()
    {
        var (servicio, _, consultas) = Armar();
        FiltroGeneral pedido = new()
        {
            Desde = Timestamp.FromDateTime(Hoy), Hasta = Timestamp.FromDateTime(Hoy.AddDays(1)),
            TextoModelo = "  model ", Top = 2
        };
        await servicio.ObtenerGenerales(pedido, new ContextoDePrueba());
        FiltroDeGenerales filtro = consultas.UltimoFiltro!;
        Exigir(filtro.Desde == Hoy && filtro.Hasta == Hoy.AddDays(1), "Traduce el período");
        Exigir(filtro is { Texto: "model", Top: 2 }, "Traduce texto y top");
        await ExcepcionAsync<EstadisticaInvalidaException>(() =>
            servicio.ObtenerGenerales(new FiltroGeneral { Top = 0 }, new ContextoDePrueba()));
        await ExcepcionAsync<EstadisticaInvalidaException>(() => servicio.ObtenerGenerales(
            new FiltroGeneral { Desde = pedido.Hasta, Hasta = pedido.Desde }, new ContextoDePrueba()));
    }

    private static async Task ModeloSinMovimientos()
    {
        var (servicio, _, _) = Armar();
        EstadisticaGrpc cifras = await servicio.ObtenerDeModelo(new ModeloConsultado { Modelo = "Nuevo" },
            new ContextoDePrueba());
        Exigir(cifras is { Modelo: "Nuevo", ReservasConfirmadas: 0, VentasAcreditadas: 0, TotalFacturado: 0 }
               && cifras.Actualizada is null, $"Un modelo sin movimientos está en cero: {cifras}");
    }

    private static async Task Interceptor()
    {
        InterceptorDeErrores interceptor = new(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<InterceptorDeErrores>.Instance);
        await ExigirEstadoAsync(interceptor, new EstadisticaInvalidaException("mal"), StatusCode.InvalidArgument);
        await ExigirEstadoAsync(interceptor, new BaseCaida(), StatusCode.Unavailable);
        await ExigirEstadoAsync(interceptor, new InvalidOperationException("detalle"), StatusCode.Internal);
    }

    private static async Task ExigirEstadoAsync(InterceptorDeErrores interceptor, Exception error, StatusCode esperado)
    {
        try
        {
            await interceptor.UnaryServerHandler<Vacio, Vacio>(new Vacio(), new ContextoDePrueba(),
                (_, _) => Task.FromException<Vacio>(error));
        }
        catch (RpcException traducido)
        {
            Exigir(traducido.StatusCode == esperado, $"{error.GetType().Name} debe ser {esperado}");
            Exigir(esperado != StatusCode.Internal || !traducido.Status.Detail.Contains("detalle"),
                "Un error interno no le muestra el detalle al cliente");
            return;
        }

        throw new InvalidOperationException("Se esperaba una RpcException");
    }

    private sealed class BaseCaida : System.Data.Common.DbException
    {
        public BaseCaida() : base("La base no responde")
        {
        }
    }

    private static async Task TerminarCanceladaAsync(Task llamada)
    {
        try
        {
            await llamada.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        throw new InvalidOperationException("La llamada debía terminar por la cancelación del cliente");
    }

    private static async Task EsperarAsync(Func<bool> condicion)
    {
        DateTime limite = DateTime.UtcNow.AddSeconds(5);
        while (!condicion())
        {
            if (DateTime.UtcNow > limite) throw new TimeoutException("No se cumplió la condición a tiempo");
            await Task.Delay(10);
        }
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
