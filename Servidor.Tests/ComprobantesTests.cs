using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Common;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;

internal static class ComprobantesTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("C01 aprobación, Compra y TXT", Aprobacion);
        yield return new("comprobante inicial usa snapshot persistido y coincide al recuperar", SnapshotPersistido);
        yield return new("fecha de solicitud no sustituye fecha de confirmación en la prueba", EtiquetaDeConfirmacion);
        yield return new("C02/C03 escritura fallida y recuperación al restablecer carpeta", DiscoRestablecido);
        yield return new("C05 aprobación cancelada conserva fecha y precio", Cancelada);
        yield return new("C06 precio posterior no cambia comprobante", PrecioPosterior);
        yield return new("C07 modelo eliminado no impide recuperación", ModeloEliminado);
        yield return new("C08 recuperación repetida no reescribe archivo válido", Idempotencia);
        yield return new("C09 datos históricos insuficientes no se inventan", Historicas);
        yield return new("C10 recuperación concurrente y cancelación no duplican Compra", Concurrencia);
        yield return new("C13 identidades históricas usan carpetas seguras", Carpetas);
        yield return new("C14 temporales incompletos no se publican", Temporales);
        yield return new("C14 publicación fallida permite nuevo intento", PublicacionFallida);
        yield return new("C08 contenido distinto se conserva para revisión", ContenidoExistente);
        yield return new("recuperación con escritura inaccesible termina y conserva aprobación", TiempoDeArranque);
        yield return new("recuperación observa cancelación de apagado", Apagado);
        yield return new("regresión última unidad confirma una y rechaza otra", UltimaUnidad);
        yield return new("regresión cancelar Pendiente no genera Compra ni comprobante", CancelarPendiente);
        yield return new("regresión cancelación SQL fallida mantiene resolutor activo", CancelacionFallida);
    }

    private static async Task Aprobacion()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        Exigir(r.Estado == EstadoDeReserva.Confirmada && e.Reservas.Compras == 1, "Debe confirmar y registrar una Compra");
        ComprobarTexto(e, r, 100);
    }

    private static async Task SnapshotPersistido()
    {
        await using EscenarioDeComprobantes e = new();
        e.Reservas.RedondearFechas = true;
        DatosDeComprobante? emitido = null;
        e.Generador.Accion = async (datos, token) =>
        {
            emitido = datos;
            await e.Disco.GenerarAsync(datos, token);
        };
        Reserva r = await e.Aprobar();
        Exigir(emitido == r.TomarDatosDeComprobante(), "El TXT inicial debe recibir exactamente el snapshot persistido");
        string texto = File.ReadAllText(e.Ruta(r));
        byte[] hash = SHA256.HashData(File.ReadAllBytes(e.Ruta(r)));
        File.Delete(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(texto == File.ReadAllText(e.Ruta(r)) && hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(e.Ruta(r))))
            && e.Reservas.Compras == 1, "Original y recuperado deben tener igual contenido y SHA-256, sin otra Compra");
        ComprobarTexto(e, r, 100);
    }

    private static Task EtiquetaDeConfirmacion()
    {
        DateTime fecha = new(2026, 10, 23, 6, 1, 2, DateTimeKind.Utc);
        string solicitud = fecha.ToLocalTime().ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        string confirmacion = fecha.AddSeconds(1).ToLocalTime().ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        string texto = $"Fecha de solicitud: {solicitud} (UTC-03:00, prueba)\nFecha de confirmación: {confirmacion} (UTC-03:00, prueba)\n";
        bool fallo = false;
        try { VerificarFechaDeConfirmacion(texto, fecha); }
        catch (Exception) { fallo = true; }
        Exigir(fallo, "Una fecha que solo coincide con la solicitud debe fallar");
        VerificarFechaDeConfirmacion(texto, fecha.AddSeconds(1));
        return Task.CompletedTask;
    }

    internal static void VerificarFechaDeConfirmacion(string texto, DateTime fechaUtc)
    {
        const string etiqueta = "Fecha de confirmación: ";
        string linea = texto.Split('\n').Single(linea => linea.StartsWith(etiqueta, StringComparison.Ordinal));
        string fecha = linea[etiqueta.Length..].Split(" (UTC", StringSplitOptions.None)[0];
        string esperada = fechaUtc.ToLocalTime().ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        Exigir(fecha == esperada, $"Fecha de confirmación esperada: {esperada}; obtenida: {fecha}");
    }

    private static async Task DiscoRestablecido()
    {
        await using EscenarioDeComprobantes e = new();
        File.WriteAllText(e.Directorio, "almacenamiento inaccesible");
        Reserva r = await e.Aprobar();
        Exigir(r.Estado == EstadoDeReserva.Confirmada && e.Reservas.Compras == 1 && !File.Exists(e.Ruta(r)), "El fallo de archivo no revierte SQL");
        File.Delete(e.Directorio);
        await e.Servicio.RecuperarComprobantesAsync();
        ComprobarTexto(e, r, 100);
        Exigir(e.Reservas.Compras == 1, "Recuperar no registra Compra");
    }

    private static async Task Cancelada()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        DateTime fecha = r.FechaAprobacion!.Value;
        await e.Servicio.CancelarReservaAsync(r.Id, e.Usuario);
        File.Delete(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        Reserva cancelada = (await e.Reservas.BuscarAsync(r.Id))!;
        Exigir(cancelada.Estado == EstadoDeReserva.Cancelada && cancelada.FechaAprobacion == fecha
            && cancelada.PrecioAprobado == 100 && e.Reservas.Compras == 1, "La cancelación debe conservar la aprobación");
        ComprobarTexto(e, cancelada, 100);
    }

    private static async Task PrecioPosterior()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        await e.ModelosServicio.ModificarModeloAsync(new FichaDeModelo(new DatosDeModelo(
            "Modelo recibo", "precio nuevo", 900, DateTime.Today.AddDays(10), ""), 2), e.Usuario);
        File.Delete(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        ComprobarTexto(e, r, 100);
        Exigir(e.Modelos.Modelo!.Datos.Precio == 900, "La recuperación no cambia el precio vigente");
    }

    private static async Task ModeloEliminado()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        await e.Servicio.CancelarReservaAsync(r.Id, e.Usuario);
        await e.ModelosServicio.EliminarModeloAsync("Modelo recibo", e.Usuario);
        File.Delete(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(e.Modelos.Modelo is null, "No debe reconstruir el modelo eliminado");
        ComprobarTexto(e, r, 100);
    }

    private static async Task Idempotencia()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        string texto = File.ReadAllText(e.Ruta(r));
        File.SetLastWriteTimeUtc(e.Ruta(r), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime marca = File.GetLastWriteTimeUtc(e.Ruta(r));
        int escrituras = e.Reservas.Actualizaciones;
        await e.Servicio.RecuperarComprobantesAsync();
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(texto == File.ReadAllText(e.Ruta(r)) && marca == File.GetLastWriteTimeUtc(e.Ruta(r))
            && escrituras == e.Reservas.Actualizaciones && e.Reservas.Compras == 1, "No debe reescribir ni actualizar reservas");
    }

    private static async Task Historicas()
    {
        await using EscenarioDeComprobantes e = new();
        DateTime fecha = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        Reserva confirmada = Reserva.Restaurar(Guid.NewGuid(), e.Usuario.NombreUsuario, 42, "Modelo recibo", EstadoDeReserva.Confirmada, fecha, fecha);
        Reserva cancelada = Reserva.Restaurar(Guid.NewGuid(), e.Usuario.NombreUsuario, null, "Modelo histórico", EstadoDeReserva.Cancelada, fecha, fecha.AddDays(1));
        await e.Reservas.AgregarAsync(confirmada, Actividad.ReservaCreada(confirmada.NombreModelo));
        await e.Reservas.AgregarAsync(cancelada, Actividad.ReservaCreada(cancelada.NombreModelo));
        Directory.CreateDirectory(Path.GetDirectoryName(e.Ruta(confirmada))!);
        File.WriteAllText(e.Ruta(confirmada), "comprobante histórico existente");
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(File.ReadAllText(e.Ruta(confirmada)) == "comprobante histórico existente" && !File.Exists(e.Ruta(cancelada))
            && confirmada.TomarDatosDeComprobante() is null && cancelada.TomarDatosDeComprobante() is null,
            "Sin datos de aprobación no se usa precio actual ni fecha de cancelación");
    }

    private static async Task Concurrencia()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        File.Delete(e.Ruta(r));
        Task[] recuperaciones = Enumerable.Range(0, 8).Select(_ => e.Servicio.RecuperarComprobantesAsync()).ToArray();
        await Task.WhenAll(recuperaciones.Append(e.Servicio.CancelarReservaAsync(r.Id, e.Usuario)));
        ComprobarTexto(e, r, 100);
        Exigir(e.Reservas.Compras == 1 && Directory.EnumerateFiles(e.Directorio, "*.txt", SearchOption.AllDirectories).Count() == 1
            && !Directory.EnumerateFiles(e.Directorio, "*.tmp", SearchOption.AllDirectories).Any(), "No debe duplicar archivos ni Compra");
    }

    private static async Task Carpetas()
    {
        await using EscenarioDeComprobantes e = new();
        foreach (string nombre in new[] { "x/y", "CON", "../", "x%002Fy", ".ana", "ana " })
        {
            DatosDeComprobante datos = new(Guid.NewGuid(), nombre, "Modelo anterior", 25, DateTime.UtcNow, DateTime.UtcNow);
            await e.Disco.GenerarAsync(datos);
        }
        string[] carpetas = Directory.GetDirectories(e.Directorio);
        Exigir(carpetas.Length == 6 && carpetas.All(c => Directory.GetDirectories(c).Length == 0)
            && Directory.EnumerateFiles(e.Directorio, "*.txt", SearchOption.AllDirectories).Count() == 6,
            "Los nombres históricos no deben crear rutas anidadas ni colisiones");
    }

    private static async Task Temporales()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        File.Delete(e.Ruta(r));
        File.WriteAllText(e.Ruta(r) + ".tmp", "incompleto anterior");
        File.WriteAllText(e.Ruta(r) + $".{Guid.NewGuid():N}.tmp", "incompleto nuevo");
        await e.Servicio.RecuperarComprobantesAsync();
        ComprobarTexto(e, r, 100);
        Exigir(!Directory.EnumerateFiles(e.Directorio, "*.tmp", SearchOption.AllDirectories).Any(), "Los temporales no son comprobantes válidos");
    }

    private static async Task PublicacionFallida()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        File.Delete(e.Ruta(r));
        Directory.CreateDirectory(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(!File.Exists(e.Ruta(r)) && e.Reservas.Compras == 1
            && !Directory.EnumerateFiles(e.Directorio, "*.tmp", SearchOption.AllDirectories).Any(), "No debe dejar temporal ni cambiar SQL si Move falla");
        Directory.Delete(e.Ruta(r));
        await e.Servicio.RecuperarComprobantesAsync();
        ComprobarTexto(e, r, 100);
    }

    private static async Task ContenidoExistente()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva r = await e.Aprobar();
        File.WriteAllText(e.Ruta(r), "formato histórico diferente que requiere revisión");
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(File.ReadAllText(e.Ruta(r)) == "formato histórico diferente que requiere revisión", "No debe sobrescribir un contenido existente");
    }

    private static async Task TiempoDeArranque()
    {
        await using EscenarioDeComprobantes e = new();
        await e.Aprobar();
        e.Generador.Accion = (_, token) => Task.Delay(Timeout.Infinite, token);
        Stopwatch tiempo = Stopwatch.StartNew();
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(tiempo.Elapsed < TimeSpan.FromSeconds(8) && e.Reservas.Compras == 1, "Debe abandonar la recuperación sin perder la aprobación");
    }

    private static async Task Apagado()
    {
        await using EscenarioDeComprobantes e = new();
        using CancellationTokenSource cierre = new();
        cierre.Cancel();
        try { await e.Servicio.RecuperarComprobantesAsync(cierre.Token); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Debe observar la cancelación externa");
    }

    private static async Task UltimaUnidad()
    {
        await using EscenarioDeComprobantes e = new(stock: 1);
        Guid a = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        Guid b = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
        Reserva[] reservas = { (await e.Reservas.BuscarAsync(a))!, (await e.Reservas.BuscarAsync(b))! };
        Exigir(reservas.Count(r => r.Estado == EstadoDeReserva.Confirmada) == 1 && reservas.Count(r => r.Estado == EstadoDeReserva.Rechazada) == 1
            && e.Reservas.Compras == 1 && reservas.Single(r => r.Estado == EstadoDeReserva.Rechazada).TomarDatosDeComprobante() is null,
            "Una sola unidad permite una Compra y un comprobante");
    }

    private static async Task CancelarPendiente()
    {
        await using EscenarioDeComprobantes e = new(plazo: TimeSpan.FromHours(1));
        Guid id = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        await e.Servicio.CancelarReservaAsync(id, e.Usuario);
        await e.Servicio.RecuperarComprobantesAsync();
        Reserva r = (await e.Reservas.BuscarAsync(id))!;
        Exigir(r.Estado == EstadoDeReserva.Cancelada && r.TomarDatosDeComprobante() is null && e.Reservas.Compras == 0
            && !File.Exists(e.Ruta(r)), "Cancelar Pendiente no demuestra una aprobación");
    }

    private static async Task CancelacionFallida()
    {
        await using EscenarioDeComprobantes e = new(plazo: TimeSpan.FromMilliseconds(80));
        Guid id = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        e.Reservas.FallarCancelacion = true;
        try { await e.Servicio.CancelarReservaAsync(id, e.Usuario); }
        catch (FallaSql) { }
        Exigir((await e.Reservas.BuscarAsync(id))!.Estado == EstadoDeReserva.Pendiente, "El rollback mantiene Pendiente");
        await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
        Reserva r = (await e.Reservas.BuscarAsync(id))!;
        Exigir(r.Estado == EstadoDeReserva.Confirmada && e.Reservas.Compras == 1, "El resolutor no debe cancelarse antes de persistir");
        ComprobarTexto(e, r, 100);
    }

    private static void ComprobarTexto(EscenarioDeComprobantes e, Reserva r, decimal precio)
    {
        string texto = File.ReadAllText(e.Ruta(r));
        Exigir(texto.Contains(r.Id.ToString()) && texto.Contains($"Precio: {precio:0.00}".Replace(',', '.')),
            "El TXT debe usar id y precio históricos");
        VerificarFechaDeConfirmacion(texto, r.FechaAprobacion!.Value);
    }
    private static void Exigir(bool cumple, string texto) => Pruebas.Exigir(cumple, texto);
}

internal sealed class EscenarioDeComprobantes : IAsyncDisposable
{
    public string Base { get; } = Path.GetFullPath(Path.Combine("datos", "pruebas-comprobantes", Guid.NewGuid().ToString("N")));
    public string Directorio => Path.Combine(Base, "comprobantes");
    public Usuario Usuario { get; } = new("autor", "clave123");
    public ReservasEnPrueba Reservas { get; } = new();
    public ModelosDePrueba Modelos { get; }
    public ServicioDeModelos ModelosServicio { get; }
    public ServicioDeReservas Servicio { get; }
    public ComprobantesEnDisco Disco { get; }
    public GeneradorDelegado Generador { get; }
    private readonly CancellationTokenSource _apagado = new();
    public EscenarioDeComprobantes(int stock = 2, TimeSpan? plazo = null)
    {
        Directory.CreateDirectory(Base);
        VehiculoModelo modelo = new(new FichaDeModelo(new DatosDeModelo("Modelo recibo", "prueba", 100, DateTime.Today.AddDays(10), ""), stock), Usuario) { Id = 42 };
        Modelos = new(modelo);
        Disco = new(Directorio);
        Generador = new(Disco.GenerarAsync);
        CandadoGlobal candado = new();
        Servicio = new(Reservas, Modelos, candado, Generador, plazo ?? TimeSpan.Zero, _apagado.Token);
        ModelosServicio = new(Modelos, Reservas, candado, new ImagenesEnDisco(Path.Combine(Base, "imagenes")));
    }
    public string Ruta(Reserva r) => Path.Combine(Directorio, r.NombreSolicitante, r.Id + ".txt");
    public async Task<Reserva> Aprobar()
    {
        Guid id = await Servicio.SolicitarReservaAsync("Modelo recibo", Usuario);
        await Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
        return (await Reservas.BuscarAsync(id))!;
    }
    public async ValueTask DisposeAsync()
    {
        await _apagado.CancelAsync();
        await Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
        _apagado.Dispose();
        string raiz = Path.GetFullPath(Path.Combine("datos", "pruebas-comprobantes")) + Path.DirectorySeparatorChar;
        if (!Base.StartsWith(raiz, StringComparison.Ordinal)) throw new Exception("Carpeta de pruebas fuera de la raíz prevista");
        Directory.Delete(Base, recursive: true);
    }
}

internal sealed class GeneradorDelegado : IGeneradorDeComprobantes
{
    public Func<DatosDeComprobante, CancellationToken, Task> Accion { get; set; }
    public GeneradorDelegado(Func<DatosDeComprobante, CancellationToken, Task> accion) => Accion = accion;
    public Task GenerarAsync(DatosDeComprobante datos, CancellationToken token = default) => Accion(datos, token);
}

internal sealed class ReservasEnPrueba : IRepositorioDeReservas
{
    private readonly Dictionary<Guid, Reserva> _reservas = new();
    private readonly object _sincronizacion = new();
    public int Compras { get; private set; }
    public int Actualizaciones { get; private set; }
    public bool FallarCancelacion { get; set; }
    public bool RedondearFechas { get; set; }
    private DateTime PersistirFecha(DateTime fecha)
    {
        if (!RedondearFechas) return fecha;
        long segundos = (fecha.Ticks + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond;
        return new DateTime(segundos * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }
    private Reserva Copiar(Reserva r) => Reserva.Restaurar(r.Id, r.NombreSolicitante, r.ModeloId, r.NombreModelo, r.Estado,
        PersistirFecha(r.FechaCreacion), PersistirFecha(r.UltimaActualizacion), r.PrecioAprobado,
        r.FechaAprobacion is DateTime fecha ? PersistirFecha(fecha) : null);
    public Task AgregarAsync(Reserva r, Actividad actividad) { lock (_sincronizacion) _reservas.Add(r.Id, Copiar(r)); return Task.CompletedTask; }
    public Task<Reserva?> BuscarAsync(Guid id) { lock (_sincronizacion) return Task.FromResult(_reservas.TryGetValue(id, out Reserva? r) ? Copiar(r) : null); }
    public Task ActualizarEstadoAsync(Reserva r, Actividad? actividad)
    {
        lock (_sincronizacion)
        {
            if (FallarCancelacion && r.Estado == EstadoDeReserva.Cancelada) throw new FallaSql();
            _reservas[r.Id] = Copiar(r);
            Actualizaciones++;
            if (actividad?.Tipo == TipoActividad.Compra) Compras++;
        }
        return Task.CompletedTask;
    }
    private IReadOnlyList<Reserva> Copias(Func<Reserva, bool> filtro) { lock (_sincronizacion) return _reservas.Values.Where(filtro).Select(Copiar).ToArray(); }
    public Task<IReadOnlyList<Reserva>> ListarDeAsync(string usuario) => Task.FromResult(Copias(r => r.NombreSolicitante == usuario));
    public Task<IReadOnlyList<Reserva>> ListarPendientesAsync() => Task.FromResult(Copias(r => r.EstaPendiente));
    public Task<IReadOnlyList<Reserva>> ListarParaComprobantesAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Copias(r => r.Estado is EstadoDeReserva.Confirmada or EstadoDeReserva.Cancelada));
    }
    public Task<int> ContarConfirmadasAsync(int id) => Task.FromResult(Copias(r => r.ModeloId == id && r.Estado == EstadoDeReserva.Confirmada).Count);
    public Task<int> ContarActivasAsync(int id) => Task.FromResult(Copias(r => r.ModeloId == id && r.EstaActiva).Count);
}
