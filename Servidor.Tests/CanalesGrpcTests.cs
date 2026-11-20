using Contratos.Principal;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;
using Servidor.Grpc;

// Servicios gRPC del servidor principal (§6.1) sobre los mismos servicios de dominio que el
// protocolo TCP, y la traducción de errores a códigos gRPC (§6.3).
internal static class CanalesGrpcTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("G01 reservar para pago guarda el pago en curso y bloquea la cancelación", ReservarParaPago);
        yield return new("G02 liberar el pago vuelve a permitir cancelar y no escribe si no cambia", LiberarPago);
        yield return new("G03 el catálogo gRPC incluye agotados, la búsqueda TCP no y un modelo inexistente es NotFound", CatalogoConAgotados);
        yield return new("G04 los errores del dominio llegan con su código gRPC", CodigosDeError);
        yield return new("G05 los argumentos inválidos se rechazan antes del dominio", ArgumentosInvalidos);
        yield return new("G06 autenticar reusa el login y deja el inicio en el historial", Autenticar);
    }

    private static async Task ReservarParaPago()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva reserva = await e.Aprobar();
        ReservasGrpc grpc = new(e.Servicio);
        Guid pago = Guid.NewGuid();
        SolicitudDePago solicitud = new() { IdReserva = reserva.Id.ToString(), Usuario = "AUTOR", IdPago = pago.ToString() };
        ReservaParaPago respuesta = await grpc.ReservarParaPago(solicitud, new ContextoGrpcDePrueba());
        await grpc.ReservarParaPago(solicitud, new ContextoGrpcDePrueba());
        Exigir(respuesta.Importe == 100 && respuesta.Modelo == "Modelo recibo", "Se cobra el precio reservado");
        Exigir((await e.Reservas.BuscarAsync(reserva.Id))!.IdPagoEnCurso == pago, "El pago en curso queda guardado");
        await Pruebas.Excepcion<DominioException>(() => e.Servicio.CancelarReservaAsync(reserva.Id, e.Usuario));
        await Pruebas.Excepcion<DominioException>(() => e.Servicio.ReservarParaPagoAsync(reserva.Id, "autor", Guid.NewGuid()));
        await Pruebas.Excepcion<AccesoDenegadoException>(() => e.Servicio.ReservarParaPagoAsync(reserva.Id, "otro", pago));
        await Pruebas.Excepcion<RecursoInexistenteException>(() => e.Servicio.ReservarParaPagoAsync(Guid.NewGuid(), "autor", pago));
    }

    private static async Task LiberarPago()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva reserva = await e.Aprobar();
        Guid pago = Guid.NewGuid();
        await e.Servicio.ReservarParaPagoAsync(reserva.Id, "autor", pago);
        int antes = e.Reservas.Actualizaciones;
        int pagos = e.Reservas.CambiosDePago;
        await e.Servicio.LiberarPagoAsync(reserva.Id, Guid.NewGuid());
        Exigir((await e.Reservas.BuscarAsync(reserva.Id))!.IdPagoEnCurso == pago, "Liberar otro pago no toca el pago en curso");
        Exigir(e.Reservas.CambiosDePago == pagos, "Liberar otro pago no escribe en la base");
        await new ReservasGrpc(e.Servicio).LiberarPago(
            new LiberacionDePago { IdReserva = reserva.Id.ToString(), IdPago = pago.ToString() }, new ContextoGrpcDePrueba());
        Exigir((await e.Reservas.BuscarAsync(reserva.Id))!.IdPagoEnCurso is null, "El pago rechazado se libera");
        Exigir(e.Reservas.Actualizaciones == antes, "Liberar no cambia el estado de la reserva");
        await e.Servicio.CancelarReservaAsync(reserva.Id, e.Usuario);
        Exigir((await e.Reservas.BuscarAsync(reserva.Id))!.Estado == EstadoDeReserva.Cancelada, "Sin pago en curso se cancela");
    }

    private static async Task CatalogoConAgotados()
    {
        Usuario creador = new("creador", "clave123");
        ModelosEnMemoria repositorio = new(
            (Modelo("Agotado", 1, creador), 1),
            (Modelo("Disponible", 3, creador), 1));
        ServicioDeModelos servicio = new(repositorio, new ReservasEnPrueba(), new CandadoGlobal(), null!);
        CatalogoGrpc grpc = new(servicio);
        ListaDeModelos todos = await grpc.ListarModelos(new FiltroCatalogo(), new ContextoGrpcDePrueba());
        ListaDeModelos filtrados = await grpc.ListarModelos(new FiltroCatalogo { Texto = " agot " }, new ContextoGrpcDePrueba());
        IReadOnlyList<LecturaDeModelo> busquedaTcp = await servicio.BuscarAsync(FiltroDeModelos.SinFiltros);
        Exigir(todos.Modelos.Count == 2 && todos.Modelos.Any(m => m.Nombre == "Agotado" && m.Disponibles == 0),
            "El catálogo gRPC muestra el agotado con cero disponibles");
        Exigir(filtrados.Modelos.Count == 1 && filtrados.Modelos[0].Nombre == "Agotado", "El texto filtra por nombre");
        Exigir(busquedaTcp.Count == 1 && busquedaTcp[0].Nombre == "Disponible", "La búsqueda TCP sigue sin agotados");
        ModeloGrpc disponible = todos.Modelos.Single(m => m.Nombre == "Disponible");
        Exigir(disponible.Precio == 100 && disponible.StockTotal == 3 && disponible.Disponibles == 2
            && disponible.FechaEntrega.ToDateTime() == DateTime.SpecifyKind(DateTime.Today.AddDays(10), DateTimeKind.Utc),
            "El modelo viaja con precio, stock, disponibles y fecha de entrega");

        // §8.1: GET /api/modelos/{nombre} de un modelo que no existe es 404, no 409.
        RpcException inexistente = (RpcException)await Pruebas.Excepcion<RpcException>(() => Interceptar(
            () => grpc.ObtenerModelo(new NombreDeModelo { Nombre = "No existe" }, new ContextoGrpcDePrueba())));
        Exigir(inexistente.StatusCode == StatusCode.NotFound, $"Un modelo inexistente es NotFound y fue {inexistente.StatusCode}");
        await Pruebas.Excepcion<DominioException>(() => servicio.ConsultarLecturaAsync("No existe"));
    }

    private static async Task CodigosDeError()
    {
        await Codigo(StatusCode.Unauthenticated, new CredencialesInvalidasException("x"));
        await Codigo(StatusCode.NotFound, new RecursoInexistenteException("x"));
        await Codigo(StatusCode.PermissionDenied, new AccesoDenegadoException("x"));
        await Codigo(StatusCode.FailedPrecondition, new DominioException("x"));
        await Codigo(StatusCode.Unavailable, new FallaSql());
        RpcException interno = await Codigo(StatusCode.Internal, new InvalidOperationException("detalle privado"));
        Exigir(!interno.Status.Detail.Contains("privado"), "Un error interno no envía su detalle al cliente");
    }

    private static async Task ArgumentosInvalidos()
    {
        await using EscenarioDeComprobantes e = new();
        ReservasGrpc grpc = new(e.Servicio);
        ContextoGrpcDePrueba contexto = new();
        await Invalido(() => grpc.ObtenerReserva(new ReferenciaDeReserva { IdReserva = "no-es-guid" }, contexto));
        await Invalido(() => grpc.ListarDeUsuario(new ConsultaDeReservas { Usuario = "autor", Estado = "Inventado" }, contexto));
        await Invalido(() => grpc.ListarDeUsuario(new ConsultaDeReservas { Usuario = "autor", Estado = "1" }, contexto));
        await Invalido(() => grpc.ListarDeUsuario(new ConsultaDeReservas { Usuario = " " }, contexto));
        await Invalido(() => grpc.ReservarParaPago(new SolicitudDePago
        {
            IdReserva = Guid.NewGuid().ToString(), Usuario = "autor", IdPago = Guid.Empty.ToString()
        }, contexto));
        Reserva reserva = await e.Aprobar();
        ListaDeReservas confirmadas = await grpc.ListarDeUsuario(
            new ConsultaDeReservas { Usuario = "autor", Estado = "confirmada" }, contexto);
        ListaDeReservas pendientes = await grpc.ListarDeUsuario(
            new ConsultaDeReservas { Usuario = "autor", Estado = "Pendiente" }, contexto);
        Exigir(confirmadas.Reservas.Count == 1 && confirmadas.Reservas[0].IdReserva == reserva.Id.ToString()
            && confirmadas.Reservas[0].IdPagoEnCurso == string.Empty && pendientes.Reservas.Count == 0,
            "El estado filtra sin distinguir mayúsculas");
    }

    private static async Task Autenticar()
    {
        UsuariosEnMemoria usuarios = new();
        ActividadesEnMemoria actividades = new();
        ServicioDeUsuarios servicio = new(usuarios, actividades, new CandadoGlobal());
        await servicio.RegistrarAsync("compradora", "clave123");
        AutenticacionGrpc grpc = new(servicio);
        UsuarioAutenticado ok = await grpc.Autenticar(
            new CredencialesGrpc { Usuario = " COMPRADORA ", Clave = "clave123" }, new ContextoGrpcDePrueba());
        Exigir(ok.Usuario == "compradora", "Devuelve el nombre tal como está registrado");
        Exigir(actividades.Registradas.Single().Tipo == TipoActividad.InicioSesion, "El login web queda en el historial");
        RpcException error = (RpcException)await Pruebas.Excepcion<RpcException>(() => Interceptar(() => grpc.Autenticar(
            new CredencialesGrpc { Usuario = "compradora", Clave = "otra" }, new ContextoGrpcDePrueba())));
        Exigir(error.StatusCode == StatusCode.Unauthenticated, "La clave incorrecta es Unauthenticated");
    }

    private static async Task<RpcException> Codigo(StatusCode esperado, Exception lanzada)
    {
        Exception error = await Pruebas.Excepcion<RpcException>(() => Interceptar<Vacio>(() => throw lanzada));
        RpcException rpc = (RpcException)error;
        Exigir(rpc.StatusCode == esperado, $"{lanzada.GetType().Name} debe ser {esperado} y fue {rpc.StatusCode}");
        return rpc;
    }

    private static async Task Invalido<T>(Func<Task<T>> llamada)
        where T : class
    {
        RpcException error = (RpcException)await Pruebas.Excepcion<RpcException>(() => Interceptar(llamada));
        Exigir(error.StatusCode == StatusCode.InvalidArgument, $"Se esperaba InvalidArgument y fue {error.StatusCode}");
    }

    private static Task<T> Interceptar<T>(Func<Task<T>> llamada)
        where T : class
    {
        InterceptorDeErrores interceptor = new(NullLogger<InterceptorDeErrores>.Instance);
        return interceptor.UnaryServerHandler<Vacio, T>(new Vacio(), new ContextoGrpcDePrueba(), (_, _) => llamada());
    }

    private static VehiculoModelo Modelo(string nombre, int stock, Usuario creador)
        => new(new FichaDeModelo(new DatosDeModelo(nombre, "prueba", 100, DateTime.Today.AddDays(10), ""), stock), creador);

    private static void Exigir(bool cumple, string mensaje) => Pruebas.Exigir(cumple, mensaje);
}

internal sealed class ModelosEnMemoria : IRepositorioDeModelos
{
    public List<EventoDeIntegracion> Eventos { get; } = new();
    private readonly List<ModeloConConfirmadas> _modelos;

    public ModelosEnMemoria(params (VehiculoModelo Modelo, int Confirmadas)[] modelos)
    {
        _modelos = modelos.Select((m, indice) =>
        {
            m.Modelo.Id = indice + 1;
            return new ModeloConConfirmadas(m.Modelo, m.Confirmadas);
        }).ToList();
    }

    public Task<VehiculoModelo?> BuscarPorNombreAsync(string nombre) => Task.FromResult(
        _modelos.Select(m => m.Modelo).FirstOrDefault(m => m.Nombre.Equals(nombre, StringComparison.OrdinalIgnoreCase)));
    public Task<VehiculoModelo?> BuscarPorIdAsync(int id) => Task.FromResult(_modelos.Select(m => m.Modelo).FirstOrDefault(m => m.Id == id));
    public Task<IReadOnlyList<ModeloConConfirmadas>> ListarAsync() => Task.FromResult<IReadOnlyList<ModeloConConfirmadas>>(_modelos);
    public Task AgregarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        modelo.Id = _modelos.Count + 1;
        _modelos.Add(new ModeloConConfirmadas(modelo, 0));
        Eventos.AddRange(eventos ?? Array.Empty<EventoDeIntegracion>());
        return Task.CompletedTask;
    }
    public Task ActualizarAsync(VehiculoModelo modelo, Actividad? actividad, string? usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        Eventos.AddRange(eventos ?? Array.Empty<EventoDeIntegracion>());
        return Task.CompletedTask;
    }
    public Task EliminarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        _modelos.RemoveAll(m => m.Modelo.Id == modelo.Id);
        Eventos.AddRange(eventos ?? Array.Empty<EventoDeIntegracion>());
        return Task.CompletedTask;
    }
}

internal sealed class UsuariosEnMemoria : IRepositorioDeUsuarios
{
    private readonly Dictionary<string, Usuario> _usuarios = new(StringComparer.OrdinalIgnoreCase);
    public Task<Usuario?> BuscarAsync(string nombre) => Task.FromResult(_usuarios.GetValueOrDefault(nombre));
    public Task AgregarAsync(Usuario usuario) { _usuarios.Add(usuario.NombreUsuario, usuario); return Task.CompletedTask; }
}

internal sealed class ActividadesEnMemoria : IRepositorioDeActividades
{
    public List<Actividad> Registradas { get; } = new();
    public Task RegistrarAsync(string usuario, Actividad actividad) { Registradas.Add(actividad); return Task.CompletedTask; }
    public Task<IReadOnlyList<Actividad>> ListarDeAsync(string usuario) => Task.FromResult<IReadOnlyList<Actividad>>(Registradas);
}

// Contexto mínimo para llamar a los servicios gRPC sin Kestrel.
internal sealed class ContextoGrpcDePrueba : ServerCallContext
{
    public ContextoGrpcDePrueba(Metadata? cabeceras = null) => RequestHeadersCore = cabeceras ?? new Metadata();
    protected override string MethodCore => "/prueba/Metodo";
    protected override string HostCore => "localhost";
    protected override string PeerCore => "ipv4:127.0.0.1:1";
    protected override DateTime DeadlineCore => DateTime.MaxValue;
    protected override Metadata RequestHeadersCore { get; }
    protected override CancellationToken CancellationTokenCore => CancellationToken.None;
    protected override Metadata ResponseTrailersCore { get; } = new();
    protected override Status StatusCore { get; set; }
    protected override WriteOptions? WriteOptionsCore { get; set; }
    protected override AuthContext AuthContextCore => new(null, new Dictionary<string, List<AuthProperty>>());
    protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        => throw new NotSupportedException();
    protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
}
