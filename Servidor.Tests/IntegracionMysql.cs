using System.Diagnostics;
using System.Net.Sockets;
using Common;
using MySqlConnector;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;
using Servidor.Persistencia;

internal static class IntegracionMysql
{
    private const string Autor = "h04autor";
    private const string Clave = "clave_h04_pruebas";
    private static FabricaDeConexionesMysql Conexiones => new(
        Environment.GetEnvironmentVariable("H04_MYSQL") ?? throw new Exception("Falta H04_MYSQL de la base aislada"));
    private static string Directorio => Path.GetFullPath(
        Environment.GetEnvironmentVariable("H04_DIRECTORIO") ?? throw new Exception("Falta H04_DIRECTORIO exclusivo de pruebas"));
    private static readonly byte[] Contenido = Enumerable.Range(0, 65537).Select(i => (byte)(i % 251)).ToArray();

    public static async Task<int> Ejecutar(string[] args)
    {
        // La conexión y el directorio deben ser exclusivos de pruebas, ajenos a la instalación de desarrollo.
        if (Environment.GetEnvironmentVariable("H04_AISLADO") != "SI")
            throw new Exception("Configure H04_AISLADO=SI, H04_MYSQL y H04_DIRECTORIO para las pruebas aisladas de MySQL");
        switch (args[0])
        {
            case "--mysql":
                await PrepararUsuario();
                await ProbarBajas();
                await ProbarSqlFallido();
                await ProbarVentana("antes");
                await ProbarVentana("despues");
                Console.WriteLine("PASS | MySQL real: bajas, rollback, recuperación e interrupciones");
                break;
            case "--ventana":
                await Ventana(args[1], args[2]);
                break;
            case "--sembrar-docker":
                await PrepararUsuario();
                await CrearModelo("h04persistencia");
                Console.WriteLine("PASS | I12 datos e imagen de 65537 bytes preparados");
                break;
            case "--verificar-docker":
                await VerificarDocker(int.Parse(args[1]));
                break;
            case "--permisos":
                ProbarPermisos();
                break;
            default:
                throw new Exception("Modo de integración desconocido");
        }
        return 0;
    }

    private static async Task PrepararUsuario()
    {
        MysqlRepositorioDeUsuarios usuarios = new(Conexiones);
        if (await usuarios.BuscarAsync(Autor) is null) await usuarios.AgregarAsync(new Usuario(Autor, Clave));
    }

    private static async Task<ServicioDeModelos> CrearModelo(string nombre, bool imagen = true)
    {
        ImagenesEnDisco disco = new(Directorio);
        if (imagen) await File.WriteAllBytesAsync(Path.Combine(Directorio, nombre + ".jpg"), Contenido);
        ServicioDeModelos servicio = Servicio();
        await servicio.AltaDeModeloAsync(new FichaDeModelo(
            new DatosDeModelo(nombre, "prueba aislada H04", 100, DateTime.Today.AddDays(10), imagen ? nombre + ".jpg" : ""), 2),
            new Usuario(Autor, Clave));
        return servicio;
    }

    private static ServicioDeModelos Servicio(IRepositorioDeModelos? modelos = null) => new(
        modelos ?? new MysqlRepositorioDeModelos(Conexiones), new MysqlRepositorioDeReservas(Conexiones), new CandadoGlobal(), new ImagenesEnDisco(Directorio));

    private static async Task ProbarBajas()
    {
        foreach (bool imagen in new[] { true, false })
        {
            string nombre = "h04normal" + (imagen ? "imagen" : "sinimagen");
            ServicioDeModelos servicio = await CrearModelo(nombre, imagen);
            Pruebas.Exigir(await servicio.EliminarModeloAsync(nombre, new Usuario(Autor, Clave)), "La limpieza normal debe completarse");
            Pruebas.Exigir(await new MysqlRepositorioDeModelos(Conexiones).BuscarPorNombreAsync(nombre) is null
                && !File.Exists(Path.Combine(Directorio, nombre + ".jpg.baja")), "No debe quedar fila ni residuo");
            Pruebas.Exigir(await ContarBajas(nombre) == 1, "El DELETE y su actividad deben persistir una única vez");
            Console.WriteLine($"PASS | I0{(imagen ? 1 : 2)} MySQL real | {nombre}");
        }

        ServicioDeModelos bloqueado = await CrearModelo("h04reservado");
        await Sql("INSERT INTO reservas (id, usuario, modelo_id, nombre_modelo, estado, fecha_creacion, ultima_actualizacion, precio_reserva) " +
            "SELECT UUID(), creador, id, nombre, 'Pendiente', UTC_TIMESTAMP(), UTC_TIMESTAMP(), precio FROM modelos WHERE nombre='h04reservado'");
        bool rechazo = false;
        try { await bloqueado.EliminarModeloAsync("h04reservado", new Usuario(Autor, Clave)); }
        catch (DominioException) { rechazo = true; }
        Pruebas.Exigir(rechazo && File.Exists(Path.Combine(Directorio, "h04reservado.jpg")) && await ContarBajas("h04reservado") == 0,
            "La reserva activa debe impedir la baja antes de tocar disco");
        await Sql("UPDATE reservas SET estado='Confirmada' WHERE nombre_modelo='h04reservado'");
        rechazo = false;
        try { await bloqueado.EliminarModeloAsync("h04reservado", new Usuario(Autor, Clave)); }
        catch (DominioException) { rechazo = true; }
        Pruebas.Exigir(rechazo, "La Confirmada también debe impedir la baja");
        Console.WriteLine("PASS | I03 MySQL real | Pendiente y Confirmada impiden baja");
    }

    private static async Task ProbarSqlFallido()
    {
        const string nombre = "h04sqlfallido";
        ServicioDeModelos servicio = await CrearModelo(nombre);
        await Sql("CREATE TRIGGER h04_impide_baja BEFORE DELETE ON modelos FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='H04 DELETE rechazado'");
        try
        {
            await EsperarErrorSql(servicio, nombre);
            Pruebas.Exigir(File.ReadAllBytes(Path.Combine(Directorio, nombre + ".jpg")).SequenceEqual(Contenido)
                && await ContarBajas(nombre) == 0, "El rollback no debe perder imagen ni registrar baja");
            Console.WriteLine("PASS | I05 MySQL real | trigger 1644, rollback e imagen íntegra");
            if (OperatingSystem.IsWindows())
            {
                FileStream? bloqueo = null;
                try
                {
                    RepositorioConVentana repositorio = new(new MysqlRepositorioDeModelos(Conexiones))
                    {
                        Antes = () => { bloqueo = new FileStream(Path.Combine(Directorio, nombre + ".jpg.baja"), FileMode.Open, FileAccess.Read, FileShare.None); return Task.CompletedTask; }
                    };
                    await EsperarErrorSql(Servicio(repositorio), nombre);
                    Pruebas.Exigir(File.Exists(Path.Combine(Directorio, nombre + ".jpg.baja")) && await ContarBajas(nombre) == 0,
                        "La restauración fallida debe conservar la copia y el rollback");
                }
                finally { bloqueo?.Dispose(); }
                await servicio.ReconciliarImagenesAsync();
                Pruebas.Exigir(File.ReadAllBytes(Path.Combine(Directorio, nombre + ".jpg")).SequenceEqual(Contenido), "Debe restaurar al liberar el bloqueo");
                Console.WriteLine("PASS | I07 MySQL real | fallo de restauración no oculta SQL 1644; reconciliación recupera");
            }
        }
        finally { await Sql("DROP TRIGGER h04_impide_baja"); }

        if (OperatingSystem.IsWindows())
        {
            FileStream? bloqueo = null;
            try
            {
                RepositorioConVentana repositorio = new(new MysqlRepositorioDeModelos(Conexiones))
                {
                    Despues = () => { bloqueo = new FileStream(Path.Combine(Directorio, nombre + ".jpg.baja"), FileMode.Open, FileAccess.Read, FileShare.None); return Task.CompletedTask; }
                };
                Pruebas.Exigir(!await Servicio(repositorio).EliminarModeloAsync(nombre, new Usuario(Autor, Clave)), "Debe indicar limpieza pendiente");
                Pruebas.Exigir(await new MysqlRepositorioDeModelos(Conexiones).BuscarPorNombreAsync(nombre) is null
                    && await ContarBajas(nombre) == 1, "La baja ya confirmada no debe revertirse");
            }
            finally { bloqueo?.Dispose(); }
            await servicio.ReconciliarImagenesAsync();
            Pruebas.Exigir(!File.Exists(Path.Combine(Directorio, nombre + ".jpg.baja")), "Debe limpiar al liberar el bloqueo");
            Console.WriteLine("PASS | I06 MySQL real | commit conservado, limpieza pendiente y reintento");
        }
    }

    private static async Task EsperarErrorSql(ServicioDeModelos servicio, string nombre)
    {
        try { await servicio.EliminarModeloAsync(nombre, new Usuario(Autor, Clave)); }
        catch (MySqlException error) when (error.Number == 1644) { return; }
        throw new Exception("Debe conservarse el error SQL 1644 del trigger");
    }

    private static async Task ProbarVentana(string momento)
    {
        string nombre = "h04interrupcion" + momento;
        ServicioDeModelos servicio = await CrearModelo(nombre);
        string marcador = Path.Combine(Directorio, "ventana-" + momento);
        ProcessStartInfo inicio = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        inicio.ArgumentList.Add(typeof(IntegracionMysql).Assembly.Location);
        inicio.ArgumentList.Add("--ventana");
        inicio.ArgumentList.Add(momento);
        inicio.ArgumentList.Add(nombre);
        using Process proceso = Process.Start(inicio) ?? throw new Exception("No se inició el proceso hijo");
        Task<string> salida = proceso.StandardOutput.ReadToEndAsync();
        Task<string> errores = proceso.StandardError.ReadToEndAsync();
        try
        {
            Stopwatch reloj = Stopwatch.StartNew();
            while (!File.Exists(marcador) && !proceso.HasExited && reloj.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(25);
            Pruebas.Exigir(File.Exists(marcador), "No se alcanzó la ventana de interrupción: " + (proceso.HasExited ? await errores : "timeout"));
            proceso.Kill(entireProcessTree: true);
            await proceso.WaitForExitAsync();
        }
        finally
        {
            if (!proceso.HasExited) { proceso.Kill(entireProcessTree: true); await proceso.WaitForExitAsync(); }
            await salida;
            await errores;
        }
        bool existe = await new MysqlRepositorioDeModelos(Conexiones).BuscarPorNombreAsync(nombre) is not null;
        Pruebas.Exigir(existe == (momento == "antes") && File.Exists(Path.Combine(Directorio, nombre + ".jpg.baja")), "El estado debe corresponder a la ventana alcanzada");
        await servicio.ReconciliarImagenesAsync();
        await servicio.ReconciliarImagenesAsync();
        Pruebas.Exigir(File.Exists(Path.Combine(Directorio, nombre + ".jpg")) == existe
            && !File.Exists(Path.Combine(Directorio, nombre + ".jpg.baja")) && await ContarBajas(nombre) == (existe ? 0 : 1),
            "La recuperación debe coincidir con el commit sin duplicar actividad");
        if (existe) Pruebas.Exigir(File.ReadAllBytes(Path.Combine(Directorio, nombre + ".jpg")).SequenceEqual(Contenido), "La recuperación debe conservar los bytes");
        Console.WriteLine($"PASS | I0{(existe ? 8 : 9)} MySQL real | proceso terminado {momento} del DELETE/commit; reconciliación repetida");
    }

    private static async Task Ventana(string momento, string nombre)
    {
        Task Pausar()
        {
            File.WriteAllText(Path.Combine(Directorio, "ventana-" + momento), momento);
            return Task.Delay(Timeout.Infinite);
        }
        RepositorioConVentana repositorio = new(new MysqlRepositorioDeModelos(Conexiones));
        if (momento == "antes") repositorio.Antes = Pausar; else repositorio.Despues = Pausar;
        await Servicio(repositorio).EliminarModeloAsync(nombre, new Usuario(Autor, Clave));
    }

    private static async Task VerificarDocker(int puerto)
    {
        using CancellationTokenSource limite = new(TimeSpan.FromSeconds(15));
        using TcpClient cliente = new();
        await cliente.ConnectAsync("127.0.0.1", puerto, limite.Token);
        await using NetworkStream red = cliente.GetStream();
        CodecDeTramas codec = new();
        async Task<RespuestaDelServidor> Pedir(int cmd, string texto)
        {
            await codec.EscribirAsync(red, new Trama(cmd, TextoUtf8.Codificar(texto)), limite.Token);
            return RespuestaDelServidor.Decodificar(await codec.LeerAsync(red, limite.Token));
        }
        await using RespuestaDelServidor login = await Pedir(Comandos.IniciarSesion, Mensajes.Unir(Autor, Clave));
        Pruebas.Exigir(login.Estado == Estados.Ok, login.ContenidoComoTexto());
        await using RespuestaDelServidor detalle = await Pedir(Comandos.ConsultarModelo, "h04persistencia");
        Pruebas.Exigir(detalle.Estado == Estados.Ok && detalle.ContenidoComoTexto().Contains("h04persistencia.jpg"), "Debe persistir referencia MySQL");
        await using RespuestaDelServidor descarga = await Pedir(Comandos.DescargarImagen, "h04persistencia");
        Pruebas.Exigir(descarga.Estado == Estados.Ok, descarga.ContenidoComoTexto());
        await using MemoryStream bytes = new();
        await new TransferenciaPorPartes(red).RecibirAsync(bytes, Contenido.Length, limite.Token);
        Pruebas.Exigir(bytes.ToArray().SequenceEqual(Contenido)
            && File.ReadAllBytes(Path.Combine(Directorio, "h04persistencia.jpg")).SequenceEqual(Contenido), "Host y TCP deben conservar los mismos 65537 bytes");
        Console.WriteLine("PASS | I12 servidor Docker real | login, MySQL, descarga por bloques y bind mount íntegros");
    }

    private static void ProbarPermisos()
    {
        ImagenesEnDisco disco = new(Directorio);
        bool rechazo = false;
        try { disco.Apartar("permiso.jpg"); }
        catch (AlmacenDeImagenesException) { rechazo = true; }
        Pruebas.Exigir(rechazo && !disco.Descartar("descartar.jpg") && !disco.Restaurar("restaurar.jpg"),
            "El bind mount read-only debe rechazar renombrado, borrado y restauración");
        disco.Reconciliar(new HashSet<string> { "permiso.jpg", "restaurar.jpg" });
        Pruebas.Exigir(File.Exists(Path.Combine(Directorio, "permiso.jpg"))
            && File.Exists(Path.Combine(Directorio, "restaurar.jpg.baja"))
            && File.Exists(Path.Combine(Directorio, "descartar.jpg.baja")), "Ningún archivo válido debe perderse por permisos");
        Console.WriteLine("PASS | I04/I06/I07/I10 Linux | bind mount read-only conserva copias y registra fallos");
    }

    private static async Task Sql(string sql)
    {
        await using MySqlConnection conexion = await Conexiones.AbrirAsync();
        await using MySqlCommand comando = new(sql, conexion);
        await comando.ExecuteNonQueryAsync();
    }

    private static async Task<int> ContarBajas(string nombre)
    {
        await using MySqlConnection conexion = await Conexiones.AbrirAsync();
        await using MySqlCommand comando = new("SELECT COUNT(*) FROM actividades WHERE tipo='ModeloEliminado' AND detalle=@detalle", conexion);
        comando.Parameters.AddWithValue("@detalle", "Eliminó el modelo " + nombre);
        return Convert.ToInt32(await comando.ExecuteScalarAsync());
    }
}

// Solo en pruebas: permite detener el proceso exactamente antes del DELETE o después del commit
// real, antes de que el servicio continúe con Descartar. El código de producción no recibe hooks.
internal sealed class RepositorioConVentana : IRepositorioDeModelos
{
    private readonly IRepositorioDeModelos _real;
    public Func<Task>? Antes { get; set; }
    public Func<Task>? Despues { get; set; }
    public RepositorioConVentana(IRepositorioDeModelos real) => _real = real;
    public Task<VehiculoModelo?> BuscarPorNombreAsync(string nombre) => _real.BuscarPorNombreAsync(nombre);
    public Task<VehiculoModelo?> BuscarPorIdAsync(int id) => _real.BuscarPorIdAsync(id);
    public Task<IReadOnlyList<ModeloConConfirmadas>> ListarAsync() => _real.ListarAsync();
    public Task AgregarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null) => _real.AgregarAsync(modelo, actividad, usuario, eventos);
    public Task ActualizarAsync(VehiculoModelo modelo, Actividad? actividad, string? usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null) => _real.ActualizarAsync(modelo, actividad, usuario, eventos);
    public async Task EliminarAsync(VehiculoModelo modelo, Actividad actividad, string usuario, IReadOnlyCollection<EventoDeIntegracion>? eventos = null)
    {
        if (Antes is not null) await Antes();
        await _real.EliminarAsync(modelo, actividad, usuario, eventos);
        if (Despues is not null) await Despues();
    }
}
