using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Common;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;

Console.WriteLine($"Validación de archivos y reservas | {RuntimeInformation.OSDescription} | .NET {Environment.Version}");
if (args.Length > 0 && args[0].StartsWith("--recuperacion-", StringComparison.Ordinal))
    return await CierreInseguroIntegracion.Ejecutar(args);
if (args.Length > 0 && args[0].StartsWith("--comprobantes-", StringComparison.Ordinal))
    return await ComprobantesMysqlTests.Ejecutar(args);
if (args.Length > 0 && args[0] != "--progreso") return await IntegracionMysql.Ejecutar(args);
int fallidas = 0;
int aprobadas = 0;
int omitidas = 0;
IEnumerable<Prueba> casos = args.Length > 0 ? RecuperacionComprobantesTests.Casos()
    : Pruebas.Casos().Concat(ComprobantesTests.Casos()).Concat(NumeracionComprobantesTests.Casos())
        .Concat(CierreInseguroTests.Casos()).Concat(RecuperacionComprobantesTests.Casos())
        .Concat(ReservaVentaTests.Casos()).Concat(CanalesGrpcTests.Casos()).Concat(EventosDeIntegracionTests.Casos()).Concat(VentasYAdministracionTests.Casos());
foreach (var prueba in casos)
{
    if (prueba.SoloWindows && !OperatingSystem.IsWindows())
    {
        Console.WriteLine($"NO APLICA | {prueba.Nombre} | bloqueo de archivos de Windows");
        omitidas++;
        continue;
    }

    try
    {
        await prueba.Ejecutar().WaitAsync(TimeSpan.FromSeconds(prueba.SegundosMaximos));
        Console.WriteLine($"PASS | {prueba.Nombre}");
        aprobadas++;
    }
    catch (Exception error)
    {
        Console.WriteLine($"FAIL | {prueba.Nombre} | {error}");
        fallidas++;
    }
}
Console.WriteLine($"RESULTADO | PASS={aprobadas} FAIL={fallidas} NO_APLICA={omitidas}");
return fallidas == 0 ? 0 : 1;

internal sealed record Prueba(string Nombre, Func<Task> Ejecutar, bool SoloWindows = false, int SegundosMaximos = 15);

internal static class Pruebas
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("I01 baja con imagen", BajaNormal);
        yield return new("I02 baja sin imagen", BajaSinImagen);
        yield return new("I03 pendientes y confirmadas impiden la baja", ReservasActivas);
        yield return new("I03 propietario ajeno no toca disco ni SQL", PropietarioAjeno);
        yield return new("I04 referencia ausente impide DELETE", ImagenAusente);
        yield return new("I04 apartar no sobrescribe un .baja anterior", ColisionDeBaja);
        yield return new("I04 fallo de renombrado impide DELETE", FalloAlApartar, true);
        yield return new("I05 error SQL conserva imagen y excepción", FalloSql);
        yield return new("I06 cliente distingue DELETE confirmado de limpieza pendiente", FalloAlDescartar, true);
        yield return new("I07 restauración fallida conserva .baja y error SQL", FalloAlRestaurar, true);
        yield return new("I08 reinicio simulado antes de commit restaura imagen", AntesDelCommit);
        yield return new("I09 reinicio simulado después de commit descarta imagen", DespuesDelCommit);
        yield return new("I10 conflicto conserva original y .baja sin sobrescribir", Conflicto);
        yield return new("I10 reconciliación elimina temporal y huérfano", Residuos);
        yield return new("I10 referencia ausente genera diagnóstico", DiagnosticoDeAusente);
        yield return new("I10 referencia protege nombre terminado en .baja", ReferenciaDeBaja);
        yield return new("I10 respeta la capitalización del sistema de archivos", MayusculasDelDirectorio);
        yield return new("I10 reconciliación informa fallo de permisos y reintenta", ReconciliacionBloqueada, true);
        yield return new("I11 consulta y modificación esperan la baja", ConsultaYModificacion);
        yield return new("I11 cambio de imagen no asocia a modelo eliminado", CambioConcurrente);
        yield return new("I11 solicitud de reserva espera baja y no crea huérfana", ReservaConcurrente);
        yield return new("I11 reserva pendiente gana y evita baja", ReservaPrimero);
        yield return new("I11 resolución primero confirma y evita baja", ResolucionPrimero);
        yield return new("I11 descarga abierta termina tras baja", DescargaAbierta);
        yield return new("I11 apertura tardía informa imagen no disponible", DescargaTardia);
        yield return new("rutas fuera del directorio se rechazan", Rutas);
    }

    private static async Task BajaNormal()
    {
        using Escenario e = new();
        await e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        Exigir(e.Repositorio.Modelo is null && !File.Exists(e.Original) && !File.Exists(e.Apartada),
            "La baja completa debe borrar fila e imagen");
        Exigir(e.Repositorio.Bajas == 1, "Debe registrar una única baja");
    }

    private static async Task BajaSinImagen()
    {
        using Escenario e = new(conImagen: false);
        await e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        Exigir(e.Repositorio.Modelo is null && !Directory.EnumerateFiles(e.Directorio).Any(),
            "No debe inventar archivos para un modelo sin imagen");
    }

    private static async Task ReservasActivas()
    {
        foreach (int confirmadas in new[] { 0, 1 })
        {
            using Escenario e = new();
            e.Reservas.Activas = 1;
            e.Reservas.Confirmadas = confirmadas;
            await Excepcion<DominioException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
            Exigir(e.Repositorio.Bajas == 0 && File.Exists(e.Original), "No debe apartar ni borrar");
        }
    }

    private static async Task PropietarioAjeno()
    {
        using Escenario e = new();
        await Excepcion<DominioException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, new Usuario("ajeno", "clave123")));
        Exigir(e.Repositorio.Bajas == 0 && File.Exists(e.Original), "La propiedad se valida antes del disco");
    }

    private static async Task ImagenAusente()
    {
        using Escenario e = new();
        File.Delete(e.Original);
        await Excepcion<AlmacenDeImagenesException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
        Exigir(e.Repositorio.Bajas == 0 && e.Repositorio.Modelo is not null, "La referencia ausente no es imagen opcional");
    }

    private static async Task ColisionDeBaja()
    {
        using Escenario e = new();
        File.WriteAllText(e.Apartada, "copia recuperable anterior");
        await Excepcion<AlmacenDeImagenesException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
        Exigir(File.ReadAllText(e.Apartada) == "copia recuperable anterior" && File.ReadAllText(e.Original) == Escenario.Contenido,
            "Ninguna copia debe sobrescribirse");
        Exigir(e.Repositorio.Bajas == 0, "No debe llegar al DELETE");
    }

    private static async Task FalloAlApartar()
    {
        using Escenario e = new();
        using (FileStream bloqueo = Bloquear(e.Original))
            await Excepcion<AlmacenDeImagenesException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
        Exigir(e.Repositorio.Bajas == 0 && File.ReadAllText(e.Original) == Escenario.Contenido, "Debe preservar el modelo");
    }

    private static async Task FalloSql()
    {
        using Escenario e = new();
        FallaSql sql = new();
        e.Repositorio.AntesDeBorrar = () => throw sql;
        Exception error = await Excepcion<FallaSql>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
        Exigir(ReferenceEquals(error, sql) && e.Repositorio.Modelo is not null, "Debe preservar el error original");
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido && !File.Exists(e.Apartada), "Debe restaurar los mismos bytes");
    }

    private static async Task FalloAlDescartar()
    {
        using Escenario e = new();
        FileStream? bloqueo = null;
        try
        {
            e.Repositorio.DespuesDeBorrar = () => bloqueo = Bloquear(e.Apartada);
            await using Canal canal = await Canal.Crear(e);
            await using RespuestaDelServidor respuesta = await canal.Pedir(Comandos.BajaDeModelo, e.Nombre);
            Exigir(respuesta.Estado == Estados.Error && respuesta.ContenidoComoTexto().Contains("eliminado")
                && respuesta.ContenidoComoTexto().Contains("pendiente"), "No debe informar éxito total ni que el modelo sigue existiendo");
            Exigir(e.Repositorio.Modelo is null && File.Exists(e.Apartada), "Debe conservar el residuo del DELETE confirmado");
            bloqueo!.Dispose();
            bloqueo = null;
            await e.Servicio.ReconciliarImagenesAsync();
            Exigir(!File.Exists(e.Apartada), "El próximo arranque debe limpiar el residuo desbloqueado");
            await using RespuestaDelServidor siguiente = await canal.Pedir(Comandos.ConsultarModelo, e.Nombre);
            Exigir(siguiente.Estado == Estados.Error && siguiente.ContenidoComoTexto().Contains("No existe"), "La conexión debe seguir sincronizada");
        }
        finally { bloqueo?.Dispose(); }
    }

    private static async Task FalloAlRestaurar()
    {
        using Escenario e = new();
        FileStream? bloqueo = null;
        FallaSql sql = new();
        try
        {
            e.Repositorio.AntesDeBorrar = () => { bloqueo = Bloquear(e.Apartada); throw sql; };
            Exception error = await Excepcion<FallaSql>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
            Exigir(ReferenceEquals(error, sql) && e.Repositorio.Modelo is not null && File.Exists(e.Apartada)
                && !File.Exists(e.Original), "Debe conservar la copia y la excepción SQL");
        }
        finally { bloqueo?.Dispose(); }
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido && !File.Exists(e.Apartada), "Debe recuperarse tras liberar el archivo");
    }

    private static async Task AntesDelCommit()
    {
        using Escenario e = new();
        e.Imagenes.Apartar(e.Archivo);
        await e.Servicio.ReconciliarImagenesAsync();
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido && !File.Exists(e.Apartada), "La fila existente decide restaurar");
    }

    private static async Task DespuesDelCommit()
    {
        using Escenario e = new();
        e.Imagenes.Apartar(e.Archivo);
        e.Repositorio.Modelo = null;
        await e.Servicio.ReconciliarImagenesAsync();
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(!File.Exists(e.Original) && !File.Exists(e.Apartada), "La baja confirmada decide descartar");
    }

    private static async Task Conflicto()
    {
        using Escenario e = new();
        File.WriteAllText(e.Apartada, "copia en conflicto");
        await e.Servicio.ReconciliarImagenesAsync();
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido && File.ReadAllText(e.Apartada) == "copia en conflicto",
            "Un conflicto necesita diagnóstico y revisión, nunca sobrescritura");
    }

    private static async Task Residuos()
    {
        using Escenario e = new();
        File.WriteAllText(Path.Combine(e.Directorio, "incompleta.jpg.tmp"), "parcial");
        File.WriteAllText(Path.Combine(e.Directorio, "huerfana.jpg"), "sin modelo");
        File.WriteAllText(Path.Combine(e.Directorio, "eliminada.jpg.baja"), "sin modelo");
        await e.Servicio.ReconciliarImagenesAsync();
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(Directory.EnumerateFiles(e.Directorio).Single() == e.Original, "Solo debe quedar la imagen referenciada");
    }

    private static async Task DiagnosticoDeAusente()
    {
        using Escenario e = new();
        File.Delete(e.Original);
        TextWriter anterior = Console.Error;
        using StringWriter errores = new();
        try
        {
            Console.SetError(errores);
            await e.Servicio.ReconciliarImagenesAsync();
        }
        finally { Console.SetError(anterior); }
        Exigir(errores.ToString().Contains(e.Archivo), "La referencia ausente debe diagnosticarse");
        Exigir(e.Repositorio.Modelo is not null, "No debe borrar el modelo ni inventar una imagen");
    }

    private static Task ReferenciaDeBaja()
    {
        using Escenario e = new();
        File.WriteAllText(e.Apartada, "imagen referenciada con sufijo especial");
        e.Imagenes.Reconciliar(new HashSet<string> { e.Archivo + ".baja" });
        Exigir(File.ReadAllText(e.Apartada) == "imagen referenciada con sufijo especial", "La referencia explícita prevalece sobre el sufijo");
        return Task.CompletedTask;
    }

    private static Task MayusculasDelDirectorio()
    {
        using Escenario e = new();
        bool ignoraMayusculas = File.Exists(Path.Combine(e.Directorio, e.Archivo.ToUpperInvariant()));
        e.Imagenes.Reconciliar(new HashSet<string> { e.Archivo.ToUpperInvariant() });
        Exigir(File.Exists(e.Original) == ignoraMayusculas,
            "Debe conservar si la referencia resuelve al archivo; limpiar el huérfano si son nombres distintos");
        if (ignoraMayusculas) Exigir(File.ReadAllText(e.Original) == Escenario.Contenido, "Debe conservar los bytes");
        return Task.CompletedTask;
    }

    private static async Task ReconciliacionBloqueada()
    {
        using Escenario e = new();
        e.Imagenes.Apartar(e.Archivo);
        using (FileStream bloqueo = Bloquear(e.Apartada))
            await e.Servicio.ReconciliarImagenesAsync();
        Exigir(File.Exists(e.Apartada), "El fallo debe conservar la copia");
        await e.Servicio.ReconciliarImagenesAsync();
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido, "Repetir debe restaurar tras resolver permisos");
    }

    private static async Task ConsultaYModificacion()
    {
        using Escenario e = new();
        var dentro = Señal();
        var seguir = Señal();
        e.Repositorio.EsperarAntesDeBorrar = async () => { dentro.SetResult(); await seguir.Task; };
        Task baja = e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        await dentro.Task;
        Task consulta = e.Servicio.ConsultarLecturaAsync(e.Nombre);
        Task modificacion = e.Servicio.ModificarModeloAsync(e.Ficha, e.Usuario);
        Exigir(!consulta.IsCompleted && !modificacion.IsCompleted, "Deben esperar el candado mientras la imagen está apartada");
        seguir.SetResult();
        await baja;
        await Excepcion<DominioException>(() => consulta);
        await Excepcion<DominioException>(() => modificacion);
    }

    private static async Task CambioConcurrente()
    {
        using Escenario e = new();
        var dentro = Señal();
        var seguir = Señal();
        e.Repositorio.EsperarAntesDeBorrar = async () => { dentro.SetResult(); await seguir.Task; };
        Task baja = e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        await dentro.Task;
        Task cambio = e.Servicio.CambiarImagenDeModeloAsync(e.Nombre, "nueva.jpg", e.Usuario);
        Exigir(!cambio.IsCompleted, "La asociación de la imagen debe esperar el candado");
        seguir.SetResult();
        await baja;
        await Excepcion<DominioException>(() => cambio);
        Exigir(e.Repositorio.Actualizaciones == 0, "No debe actualizar un modelo eliminado");
    }

    private static async Task ReservaConcurrente()
    {
        using Escenario e = new();
        var dentro = Señal();
        var seguir = Señal();
        e.Repositorio.EsperarAntesDeBorrar = async () => { dentro.SetResult(); await seguir.Task; };
        Task baja = e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        await dentro.Task;
        Task solicitud = e.ServicioReservas.SolicitarReservaAsync(e.Nombre, e.Usuario);
        Exigir(!solicitud.IsCompleted, "La reserva debe esperar el mismo candado");
        seguir.SetResult();
        await baja;
        await Excepcion<DominioException>(() => solicitud);
        Exigir(e.Reservas.Creadas == 0, "No debe crear una reserva sin modelo");
    }

    private static async Task ReservaPrimero()
    {
        using Escenario e = new();
        await e.ServicioReservas.SolicitarReservaAsync(e.Nombre, e.Usuario);
        await Excepcion<DominioException>(() => e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario));
        Exigir(e.Repositorio.Bajas == 0 && File.Exists(e.Original), "La Pendiente impide la baja");
    }

    private static async Task ResolucionPrimero()
    {
        using Escenario e = new();
        Reserva pendiente = new(e.Usuario, e.Repositorio.Modelo!);
        await e.Reservas.AgregarAsync(pendiente, Actividad.ReservaCreada(e.Nombre));
        ServicioDeReservas resolucion = new(e.Reservas, e.Repositorio, e.Candado,
            new ComprobantesDePrueba(), TimeSpan.Zero, e.Apagado);
        await e.Candado.TomarAsync();
        Task baja;
        try
        {
            await resolucion.ReprogramarPendientesAsync();
            baja = e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
            Exigir(!baja.IsCompleted, "La baja debe esperar el candado, detrás de la resolución");
        }
        finally { e.Candado.Liberar(); }
        await Excepcion<DominioException>(() => baja);
        await resolucion.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
        Exigir(pendiente.Estado == EstadoDeReserva.Confirmada && e.Repositorio.Bajas == 0
            && File.Exists(e.Original), "La resolución que gana conserva modelo e imagen con su reserva activa");
    }

    private static async Task DescargaAbierta()
    {
        using Escenario e = new();
        await using Stream lectura = e.Imagenes.AbrirLectura(e.Archivo);
        await e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        using StreamReader lector = new(lectura);
        Exigir(await lector.ReadToEndAsync() == Escenario.Contenido && !File.Exists(e.Original), "El handle abierto conserva los bytes sin impedir la baja");
    }

    private static async Task DescargaTardia()
    {
        using Escenario e = new();
        string imagen = (await e.Servicio.ConsultarLecturaAsync(e.Nombre)).NombreArchivoImagen;
        await e.Servicio.EliminarModeloAsync(e.Nombre, e.Usuario);
        await Excepcion<AlmacenDeImagenesException>(() => { using Stream s = e.Imagenes.AbrirLectura(imagen); return Task.CompletedTask; });
    }

    private static async Task Rutas()
    {
        using Escenario e = new();
        await Excepcion<ProtocoloException>(() => { e.Imagenes.Apartar("../fuera.jpg"); return Task.CompletedTask; });
        Exigir(File.ReadAllText(e.Original) == Escenario.Contenido, "La validación no debe tocar archivos externos");
    }

    private static FileStream Bloquear(string ruta) => new(ruta, FileMode.Open, FileAccess.Read, FileShare.None);
    private static TaskCompletionSource Señal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static void Exigir(bool cumple, string mensaje) { if (!cumple) throw new Exception(mensaje); }
    internal static async Task<Exception> Excepcion<T>(Func<Task> accion) where T : Exception
    {
        try { await accion(); }
        catch (T error) { return error; }
        throw new Exception($"Se esperaba {typeof(T).Name}");
    }
}

internal sealed class Escenario : IDisposable
{
    public const string Contenido = "bytes íntegros de la imagen de EDISON";
    public string Directorio { get; } = Path.GetFullPath(Path.Combine("datos", "h04-tests", Guid.NewGuid().ToString("N")));
    public string Nombre => "Modelo prueba";
    public string Archivo => "imagen.jpg";
    public string Original => Path.Combine(Directorio, Archivo);
    public string Apartada => Original + ".baja";
    public Usuario Usuario { get; } = new("autor", "clave123");
    public FichaDeModelo Ficha { get; }
    public ModelosDePrueba Repositorio { get; }
    public ReservasDePrueba Reservas { get; } = new();
    public ImagenesEnDisco Imagenes { get; }
    public ServicioDeModelos Servicio { get; }
    public ServicioDeReservas ServicioReservas { get; }
    public CandadoGlobal Candado { get; } = new();
    public CancellationToken Apagado => _apagado.Token;
    private readonly CancellationTokenSource _apagado = new();

    public Escenario(bool conImagen = true)
    {
        Ficha = new(new DatosDeModelo(Nombre, "prueba", 100, DateTime.Today.AddDays(10), conImagen ? Archivo : ""), 2);
        Repositorio = new(new VehiculoModelo(Ficha, Usuario));
        Imagenes = new(Directorio);
        if (conImagen) File.WriteAllText(Original, Contenido);
        Servicio = new(Repositorio, Reservas, Candado, Imagenes);
        ServicioReservas = new(Reservas, Repositorio, Candado, new ComprobantesDePrueba(), TimeSpan.FromHours(1), _apagado.Token);
    }

    public void Dispose()
    {
        _apagado.Cancel();
        _apagado.Dispose();
        string raiz = Path.GetFullPath(Path.Combine("datos", "h04-tests")) + Path.DirectorySeparatorChar;
        if (!Directorio.StartsWith(raiz, StringComparison.Ordinal)) throw new Exception("Directorio de prueba fuera de EDISON");
        Directory.Delete(Directorio, recursive: true);
    }
}

internal sealed class FallaSql : DbException { public FallaSql() : base("DELETE SQL falló (doble controlado)") { } }

internal sealed class ModelosDePrueba : IRepositorioDeModelos
{
    public VehiculoModelo? Modelo { get; set; }
    public int Bajas { get; private set; }
    public int Actualizaciones { get; private set; }
    public Action? AntesDeBorrar { get; set; }
    public Action? DespuesDeBorrar { get; set; }
    public Func<Task>? EsperarAntesDeBorrar { get; set; }
    public ModelosDePrueba(VehiculoModelo modelo) => Modelo = modelo;
    public Task<VehiculoModelo?> BuscarPorNombreAsync(string nombre) => Task.FromResult(Modelo);
    public Task<VehiculoModelo?> BuscarPorIdAsync(int id) => Task.FromResult(Modelo);
    public Task<IReadOnlyList<ModeloConConfirmadas>> ListarAsync() => Task.FromResult<IReadOnlyList<ModeloConConfirmadas>>(
        Modelo is null ? Array.Empty<ModeloConConfirmadas>() : new[] { new ModeloConConfirmadas(Modelo, 0) });
    public Task AgregarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null) => throw new NotSupportedException();
    public Task ActualizarAsync(VehiculoModelo modelo, Actividad? actividad, string? usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null) { Actualizaciones++; return Task.CompletedTask; }
    public async Task EliminarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        if (EsperarAntesDeBorrar is not null) await EsperarAntesDeBorrar();
        AntesDeBorrar?.Invoke();
        Modelo = null;
        Bajas++;
        DespuesDeBorrar?.Invoke();
    }
}

internal sealed class ReservasDePrueba : IRepositorioDeReservas
{
    public int Activas { get; set; }
    public int Confirmadas { get; set; }
    public int Creadas { get; private set; }
    private Reserva? _guardada;
    public Task<IReadOnlyList<Reserva>> ListarParaComprobantesAsync(CancellationToken token = default)
        => Task.FromResult<IReadOnlyList<Reserva>>(_guardada is null ? Array.Empty<Reserva>() : new[] { _guardada });
    public Task<int> ContarActivasAsync(int id) => Task.FromResult(Activas);
    public Task<int> ContarConfirmadasAsync(int id) => Task.FromResult(Confirmadas);
    public Task AgregarAsync(Reserva reserva, Actividad actividad) { Creadas++; Activas++; _guardada = reserva; return Task.CompletedTask; }
    public Task<Reserva?> BuscarAsync(Guid id) => Task.FromResult(_guardada?.Id == id ? _guardada : null);
    public Task ActualizarEstadoAsync(Reserva reserva, Actividad? actividad, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        _guardada = reserva;
        Confirmadas = reserva.Estado is EstadoDeReserva.Confirmada or EstadoDeReserva.Vendida ? 1 : 0;
        Activas = reserva.EstaActiva ? 1 : 0;
        return Task.CompletedTask;
    }
    public Task ActualizarPagoEnCursoAsync(Reserva reserva) { _guardada = reserva; return Task.CompletedTask; }
    public Task<IReadOnlyList<Reserva>> ListarDeAsync(string usuario) => throw new NotSupportedException();
    public Task<IReadOnlyList<Reserva>> ListarPendientesAsync() => Task.FromResult<IReadOnlyList<Reserva>>(
        _guardada is { EstaPendiente: true } ? new[] { _guardada } : Array.Empty<Reserva>());
}

internal sealed class ComprobantesDePrueba : IGeneradorDeComprobantes
{
    public Task GenerarAsync(DatosDeComprobante comprobante, CancellationToken token = default) => Task.CompletedTask;
    public Task RecuperarAsync(IReadOnlyList<DatosDeComprobante> comprobantes, CancellationToken token = default) => Task.CompletedTask;
}

internal sealed class Canal : IAsyncDisposable
{
    private readonly Socket _cliente;
    private readonly Socket _servidor;
    private readonly NetworkStream _stream;
    private readonly CancellationTokenSource _cierre = new();
    private readonly Task _atencion;
    private readonly CodecDeTramas _codec = new();
    private Canal(Socket cliente, Socket servidor, Escenario e)
    {
        _cliente = cliente;
        _servidor = servidor;
        _stream = new NetworkStream(cliente, ownsSocket: false);
        EjecutorDeComandos ejecutor = new(null!, e.Servicio, e.ServicioReservas, e.Imagenes, null!);
        SesionDeCliente sesion = new(servidor, 1, _codec, ejecutor) { UsuarioAutenticado = e.Usuario };
        _atencion = sesion.AtenderAsync(_cierre.Token);
    }
    public static async Task<Canal> Crear(Escenario e)
    {
        using Socket escucha = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        escucha.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        escucha.Listen(1);
        Socket cliente = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await cliente.ConnectAsync(escucha.LocalEndPoint!);
        Socket servidor = await escucha.AcceptAsync();
        return new(cliente, servidor, e);
    }
    public async Task<RespuestaDelServidor> Pedir(int comando, string texto)
    {
        await _codec.EscribirAsync(_stream, new Trama(comando, TextoUtf8.Codificar(texto)), _cierre.Token);
        return RespuestaDelServidor.Decodificar(await _codec.LeerAsync(_stream, _cierre.Token));
    }
    public async ValueTask DisposeAsync()
    {
        await _cierre.CancelAsync();
        _cliente.Dispose();
        _servidor.Dispose();
        await _atencion;
        await _stream.DisposeAsync();
        _cierre.Dispose();
    }
}
