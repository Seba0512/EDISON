using Contratos.Eventos;
using Contratos.Mensajeria;
using Contratos.Principal;
using Grpc.Core;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;
using Servidor.Grpc;
using Contrato = Contratos.Eventos;

// SP1 y SP3: un pago acreditado genera una sola venta, y el cambio de precio administrativo por
// gRPC exige el token y no toca las reservas ya hechas.
internal static class VentasYAdministracionTests
{
    private const string Token = "token_de_prueba_admin";

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("S01 el pago acreditado vende la reserva y avisa la venta", VentaNueva);
        yield return new("S02 el mismo pago repetido devuelve la misma venta sin duplicarla", PagoRepetido);
        yield return new("S03 reglas: usuario, importe, pago en curso, reserva y pago ya usado", PagosInvalidos);
        yield return new("S04 si la UNIQUE gana la carrera se devuelve la venta existente", CarreraEnLaBase);
        yield return new("S05 cambiar precio exige el token de administración", TokenDeAdministracion);
        yield return new("S06 el precio nuevo se publica y no cambia las reservas hechas", CambioDePrecio);
    }

    private static async Task VentaNueva()
    {
        await using EscenarioDeVentas e = await EscenarioDeVentas.CrearAsync();
        ResultadoDeVenta resultado = await e.Ventas.RegistrarVentaAsync(e.Pago(url: "https://webhook.site/x"));
        Reserva vendida = (await e.Base.Reservas.BuscarAsync(e.Reserva.Id))!;
        Exigir(resultado.Nueva && vendida.Estado == EstadoDeReserva.Vendida && vendida.IdPagoEnCurso is null,
            "La reserva queda vendida y sin pago en curso");
        Venta venta = e.Repositorio.Guardadas.Single();
        Exigir(venta.Id == resultado.IdVenta && venta.Importe == 100 && venta.Comprador == "autor"
            && venta.Fecha == new DateTime(2026, 11, 18, 15, 30, 12, DateTimeKind.Utc), "La venta guarda importe, comprador y fecha en segundos");
        Exigir(e.Repositorio.Actividades.Single().Tipo == TipoActividad.VentaPagada, "El comprador ve la venta en su historial");
        EventoDeIntegracion evento = e.Base.Reservas.Eventos.Single();
        Contrato.VentaRegistrada aviso = FormatoDeEvento.Deserializar<Contrato.VentaRegistrada>(evento.Cuerpo);
        Exigir(evento.Ruta == RutasDeEventos.VentaRegistrada && aviso.IdVenta == venta.Id && aviso.IdPago == e.IdPago
            && aviso.DescripcionModelo == "prueba" && aviso.UrlWebhook == "https://webhook.site/x" && aviso.Importe == 100,
            "El evento lleva lo que necesita el comprobante de venta");
        await Pruebas.Excepcion<DominioException>(() => e.Base.Servicio.CancelarReservaAsync(e.Reserva.Id, e.Base.Usuario));
    }

    private static async Task PagoRepetido()
    {
        await using EscenarioDeVentas e = await EscenarioDeVentas.CrearAsync();
        ResultadoDeVenta primera = await e.Ventas.RegistrarVentaAsync(e.Pago());
        ResultadoDeVenta segunda = await e.Ventas.RegistrarVentaAsync(e.Pago());
        Exigir(primera.Nueva && !segunda.Nueva && segunda.IdVenta == primera.IdVenta, "La repetición devuelve nueva:false");
        Exigir(e.Repositorio.Guardadas.Count == 1 && e.Base.Reservas.Eventos.Count == 1, "Una sola venta y un solo evento");
    }

    private static async Task PagosInvalidos()
    {
        await using EscenarioDeVentas e = await EscenarioDeVentas.CrearAsync();
        await Pruebas.Excepcion<AccesoDenegadoException>(() => e.Ventas.RegistrarVentaAsync(e.Pago() with { Usuario = "otro" }));
        await Pruebas.Excepcion<DominioException>(() => e.Ventas.RegistrarVentaAsync(e.Pago() with { Importe = 99 }));
        await Pruebas.Excepcion<DominioException>(() => e.Ventas.RegistrarVentaAsync(e.Pago() with { IdPago = Guid.NewGuid() }));
        await Pruebas.Excepcion<RecursoInexistenteException>(() => e.Ventas.RegistrarVentaAsync(e.Pago() with { IdReserva = Guid.NewGuid() }));
        Exigir(e.Repositorio.Guardadas.Count == 0
            && (await e.Base.Reservas.BuscarAsync(e.Reserva.Id))!.Estado == EstadoDeReserva.Confirmada,
            "Un aviso rechazado no vende ni cambia la reserva");
        await e.Ventas.RegistrarVentaAsync(e.Pago());
        Reserva otra = await e.Base.Aprobar();
        await e.Base.Servicio.ReservarParaPagoAsync(otra.Id, "autor", Guid.NewGuid());
        await Pruebas.Excepcion<DominioException>(() => e.Ventas.RegistrarVentaAsync(e.Pago() with { IdReserva = otra.Id }));
    }

    private static async Task CarreraEnLaBase()
    {
        await using EscenarioDeVentas e = await EscenarioDeVentas.CrearAsync();
        Venta ganadora = Venta.Restaurar(Guid.NewGuid(), e.Reserva.Id, e.IdPago, "autor", "Modelo recibo", 100, DateTime.UtcNow);
        e.Repositorio.GanaOtraVenta = ganadora;
        ResultadoDeVenta resultado = await e.Ventas.RegistrarVentaAsync(e.Pago());
        Exigir(!resultado.Nueva && resultado.IdVenta == ganadora.Id && e.Base.Reservas.Eventos.Count == 0,
            "Sin escribir nada, se informa la venta que quedó en la base");
    }

    private static async Task TokenDeAdministracion()
    {
        await using EscenarioDeComprobantes e = new();
        AdministracionGrpc grpc = new(e.ModelosServicio);
        CambioDePrecio cambio = new() { Modelo = "Modelo recibo", PrecioNuevo = 150 };
        await SinAutorizar(new TokenDeAdministracion(Token), new Metadata(), grpc, cambio);
        await SinAutorizar(new TokenDeAdministracion(Token), new Metadata { { InterceptorDeAdministracion.Cabecera, "otro" } }, grpc, cambio);
        await SinAutorizar(new TokenDeAdministracion(" "), new Metadata { { InterceptorDeAdministracion.Cabecera, " " } }, grpc, cambio);
        Exigir(e.Modelos.Modelo!.Datos.Precio == 100 && e.Modelos.Actualizaciones == 0, "Sin token válido no cambia nada");
        InterceptorDeAdministracion interceptor = new(new TokenDeAdministracion(Token));
        ModeloGrpc modelo = await interceptor.UnaryServerHandler(cambio,
            new ContextoGrpcDePrueba(new Metadata { { InterceptorDeAdministracion.Cabecera, Token } }), grpc.CambiarPrecio);
        Exigir(modelo.Precio == 150 && e.Modelos.Modelo!.Datos.Precio == 150, "Con el token correcto cambia el precio");
    }

    private static async Task CambioDePrecio()
    {
        await using EscenarioDeComprobantes e = new(stock: 3);
        Reserva hecha = await e.Aprobar();
        e.Reservas.Eventos.Clear();
        ModelosConEventos modelos = new(e.Modelos);
        ServicioDeModelos servicio = new(modelos, e.Reservas, new CandadoGlobal(), null!);
        LecturaDeModelo lectura = await servicio.CambiarPrecioAdministrativoAsync(" modelo recibo ", 175);
        Contrato.ModeloActualizado aviso = FormatoDeEvento.Deserializar<Contrato.ModeloActualizado>(modelos.Eventos.Single().Cuerpo);
        Exigir(lectura.Precio == 175 && aviso.Precio == 175 && aviso.Disponibles == 2, "Se publica el precio con la disponibilidad vigente");
        Exigir((await e.Reservas.BuscarAsync(hecha.Id))!.PrecioReservado == 100, "La reserva conserva el precio de cuando se pidió");
        Exigir(modelos.SinActividad, "El administrador no deja actividad en el historial de nadie");
        await Pruebas.Excepcion<RecursoInexistenteException>(() => servicio.CambiarPrecioAdministrativoAsync("No existe", 10));
        await Pruebas.Excepcion<DominioException>(() => servicio.CambiarPrecioAdministrativoAsync("Modelo recibo", 99_999_999_999m));
        Exigir(e.Modelos.Modelo!.Datos.Precio == 175, "Un precio inválido no cambia el vigente");
    }

    private static async Task SinAutorizar(TokenDeAdministracion token, Metadata cabeceras, AdministracionGrpc grpc,
        CambioDePrecio cambio)
    {
        InterceptorDeAdministracion interceptor = new(token);
        RpcException error = (RpcException)await Pruebas.Excepcion<RpcException>(() =>
            interceptor.UnaryServerHandler(cambio, new ContextoGrpcDePrueba(cabeceras), grpc.CambiarPrecio));
        Exigir(error.StatusCode == StatusCode.Unauthenticated, "Sin token válido la respuesta es Unauthenticated");
    }

    private static void Exigir(bool cumple, string mensaje) => Pruebas.Exigir(cumple, mensaje);
}

// Reserva confirmada con un pago en curso, lista para recibir el aviso de pago acreditado.
internal sealed class EscenarioDeVentas : IAsyncDisposable
{
    private EscenarioDeVentas(EscenarioDeComprobantes escenario, Reserva reserva, Guid idPago)
    {
        Base = escenario;
        Reserva = reserva;
        IdPago = idPago;
        Repositorio = new VentasEnMemoria(escenario.Reservas);
        Ventas = new ServicioDeVentas(Repositorio, escenario.Reservas, escenario.Modelos, new CandadoGlobal());
    }

    public EscenarioDeComprobantes Base { get; }
    public Reserva Reserva { get; }
    public Guid IdPago { get; }
    public VentasEnMemoria Repositorio { get; }
    public ServicioDeVentas Ventas { get; }

    public static async Task<EscenarioDeVentas> CrearAsync()
    {
        EscenarioDeComprobantes escenario = new(stock: 3);
        Reserva reserva = await escenario.Aprobar();
        Guid idPago = Guid.NewGuid();
        await escenario.Servicio.ReservarParaPagoAsync(reserva.Id, "autor", idPago);
        escenario.Reservas.Eventos.Clear();
        return new EscenarioDeVentas(escenario, reserva, idPago);
    }

    public PagoAcreditado Pago(string? url = null)
        => new(IdPago, Reserva.Id, "AUTOR", 100, new DateTime(2026, 11, 18, 15, 30, 12, 345, DateTimeKind.Utc), url);

    public ValueTask DisposeAsync() => Base.DisposeAsync();
}

internal sealed class VentasEnMemoria : IRepositorioDeVentas
{
    private readonly ReservasEnPrueba _reservas;

    public VentasEnMemoria(ReservasEnPrueba reservas) => _reservas = reservas;

    public List<Venta> Guardadas { get; } = new();
    public List<Actividad> Actividades { get; } = new();
    // Simula otra conexión que guardó la venta entre la búsqueda y el INSERT.
    public Venta? GanaOtraVenta { get; set; }

    public Task<Venta?> BuscarPorPagoAsync(Guid idPago) => Task.FromResult(Guardadas.FirstOrDefault(v => v.IdPago == idPago));

    public async Task<bool> RegistrarAsync(Venta venta, Reserva reservaVendida, Actividad actividad,
        IReadOnlyCollection<EventoDeIntegracion> eventos)
    {
        if (GanaOtraVenta is not null)
        {
            Guardadas.Add(GanaOtraVenta);
            GanaOtraVenta = null;
        }

        if (Guardadas.Any(v => v.IdPago == venta.IdPago || v.IdReserva == venta.IdReserva))
        {
            return false;
        }

        Guardadas.Add(venta);
        Actividades.Add(actividad);
        await _reservas.ActualizarEstadoAsync(reservaVendida, null, eventos);
        return true;
    }
}

// Envuelve el repositorio de modelos de prueba para ver los eventos y la actividad de cada cambio.
internal sealed class ModelosConEventos : IRepositorioDeModelos
{
    private readonly ModelosDePrueba _real;

    public ModelosConEventos(ModelosDePrueba real) => _real = real;

    public List<EventoDeIntegracion> Eventos { get; } = new();
    public bool SinActividad { get; private set; } = true;

    public Task<VehiculoModelo?> BuscarPorNombreAsync(string nombre) => Task.FromResult(
        _real.Modelo is { } modelo && modelo.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase) ? modelo : null);
    public Task<VehiculoModelo?> BuscarPorIdAsync(int id) => _real.BuscarPorIdAsync(id);
    public Task<IReadOnlyList<ModeloConConfirmadas>> ListarAsync() => _real.ListarAsync();
    public Task AgregarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
        => throw new NotSupportedException();
    public Task ActualizarAsync(VehiculoModelo modelo, Actividad? actividad, string? usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        SinActividad &= actividad is null && usuario is null;
        Eventos.AddRange(eventos ?? Array.Empty<EventoDeIntegracion>());
        return _real.ActualizarAsync(modelo, actividad, usuario, eventos);
    }
    public Task EliminarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
        => throw new NotSupportedException();
}
