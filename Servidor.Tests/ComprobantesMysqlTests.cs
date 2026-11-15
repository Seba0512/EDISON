using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;
using Servidor.Persistencia;

internal static class ComprobantesMysqlTests
{
    private const string Autor = "recibosautor";
    private static FabricaDeConexionesMysql Conexiones => new(Environment.GetEnvironmentVariable("H04_MYSQL")
        ?? throw new Exception("Falta la conexión MySQL de las pruebas aisladas"));
    private static string Directorio => Path.Combine(Path.GetFullPath(Environment.GetEnvironmentVariable("H04_DIRECTORIO")
        ?? throw new Exception("Falta el directorio de las pruebas aisladas")), "..", "comprobantes");
    private static string Marcas => Path.GetFullPath(Path.Combine(Directorio, "..", "estado-comprobantes.txt"));
    private static readonly Guid IdHistorica = Guid.Parse("cbca1000-0000-0000-0000-000000000001");

    public static async Task<int> Ejecutar(string[] args)
    {
        if (Environment.GetEnvironmentVariable("H04_AISLADO") != "SI")
            throw new Exception("Configure H04_AISLADO=SI, H04_MYSQL y H04_DIRECTORIO para las pruebas aisladas de MySQL");
        switch (args[0])
        {
            case "--comprobantes-legacy": await SembrarAnterior(); break;
            case "--comprobantes-pre-numeracion": await SembrarNumeracionAnterior(); break;
            case "--comprobantes-numeracion-reinicio": await NumeracionComprobantesTests.DespuesDeReinicio(Conexiones, Directorio); break;
            case "--comprobantes-migracion": await VerificarMigracion(); break;
            case "--comprobantes-mysql": await CasosMysql(); break;
            case "--comprobantes-progreso": await ProbarProgreso(); break;
            case "--comprobantes-publicacion-interrumpida": await PublicarAntesDelCursor(Guid.Parse(args[1])); break;
            case "--comprobantes-precision": await PrepararUsuario(); await ProbarPrecision(); break;
            case "--comprobantes-interrupcion": await WorkerInterrumpible(); break;
            case "--comprobantes-sembrar": await SembrarDocker(); break;
            case "--comprobantes-verificar": await VerificarDocker(); break;
            case "--comprobantes-quitar": await QuitarUno(); break;
            case "--comprobantes-permisos": await ProbarSoloLectura(); break;
            default: throw new Exception("Modo de comprobantes desconocido");
        }
        return 0;
    }

    private static async Task PrepararUsuario()
    {
        MysqlRepositorioDeUsuarios usuarios = new(Conexiones);
        if (await usuarios.BuscarAsync(Autor) is null) await usuarios.AgregarAsync(new Usuario(Autor, "clave123"));
    }

    private static async Task SembrarAnterior()
    {
        await PrepararUsuario();
        await Sql("INSERT INTO reservas (id,usuario,modelo_id,nombre_modelo,estado,fecha_creacion,ultima_actualizacion) " +
            "VALUES (@id,@autor,NULL,'Modelo histórico','Confirmada','2026-09-01 10:00:00','2026-09-01 10:00:30')", ("@id", IdHistorica.ToString()), ("@autor", Autor));
        Directory.CreateDirectory(Path.Combine(Directorio, Autor));
        await File.WriteAllTextAsync(Ruta(Autor, IdHistorica), "documento histórico sin snapshot que debe conservarse");
        Console.WriteLine("PASS | migración preparada sobre esquema anterior y datos reales aislados");
    }

    private static async Task VerificarMigracion()
    {
        Reserva r = (await new MysqlRepositorioDeReservas(Conexiones).BuscarAsync(IdHistorica))!;
        Exigir(r.Estado == EstadoDeReserva.Confirmada && r.FechaCreacion == new DateTime(2026,9,1,10,0,0,DateTimeKind.Utc)
            && r.UltimaActualizacion == new DateTime(2026,9,1,10,0,30,DateTimeKind.Utc) && r.PrecioAprobado is null
            && r.FechaAprobacion is null, "La migración no debe modificar datos anteriores ni rellenar historia");
        await using ContextoMysql e = new("migracion");
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(File.ReadAllText(Ruta(Autor, IdHistorica)) == "documento histórico sin snapshot que debe conservarse", "La historia existente no debe sobrescribirse");
        Console.WriteLine("PASS | C09 migración repetida conserva filas, fechas, NULL históricos y documento existente");
        await VerificarNumeracionMigrada();
    }

    private const string ModeloMigrado = "Migracion Model Y";
    private static async Task SembrarNumeracionAnterior()
    {
        bool faltaMigracion = false;
        try { await Conexiones.EsperarDisponibilidadAsync(1, TimeSpan.Zero, CancellationToken.None); }
        catch (Common.ConfiguracionInvalidaException error) { faltaMigracion = error.Message.Contains("002_numeracion_comprobantes.sql"); }
        Exigir(faltaMigracion, "El esquema anterior debe informar la migración requerida antes del arranque");
        DateTime fecha = new(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc);
        foreach (int indice in new[] { 1, 2 })
        {
            Guid id = Guid.Parse($"cbca2000-0000-0000-0000-{indice:D12}");
            await Sql("INSERT INTO reservas (id,usuario,modelo_id,nombre_modelo,estado,fecha_creacion,ultima_actualizacion,precio_aprobado,fecha_aprobacion) " +
                "VALUES (@id,@autor,NULL,@modelo,@estado,@fecha,@fecha,100,@fecha)",
                ("@id", id.ToString()), ("@autor", Autor), ("@modelo", ModeloMigrado),
                ("@estado", indice == 1 ? "Confirmada" : "Cancelada"), ("@fecha", fecha));
            await new ComprobantesEnDisco(Directorio).GenerarAsync(new DatosDeComprobante(id, Autor, ModeloMigrado, 100, fecha, fecha));
        }
        Console.WriteLine("PASS | N07 preparados: esquema anterior diagnosticado y dos aprobaciones con GUID, una cancelada");
    }

    private static async Task VerificarNumeracionMigrada()
    {
        DateTime fecha = DateTime.UtcNow;
        MysqlRepositorioDeReservas repositorio = new(Conexiones);
        foreach (int indice in new[] { 1, 2 })
        {
            Guid id = Guid.Parse($"cbca2000-0000-0000-0000-{indice:D12}");
            Reserva anterior = (await repositorio.BuscarAsync(id))!;
            Exigir(anterior.NumeroComprobante is null && File.Exists(Ruta(Autor, id)),
                "La migración no debe renombrar ni numerar de nuevo los comprobantes anteriores");
        }
        Reserva nueva = Reserva.Restaurar(Guid.NewGuid(), Autor, null, ModeloMigrado, EstadoDeReserva.Pendiente, fecha, fecha, precioReservado: 100);
        await repositorio.AgregarAsync(nueva, Actividad.ReservaCreada(ModeloMigrado));
        nueva.Confirmar();
        await repositorio.ActualizarEstadoAsync(nueva, Actividad.Compra(ModeloMigrado));
        Reserva persistida = (await repositorio.BuscarAsync(nueva.Id))!;
        Exigir(persistida.NumeroComprobante == 3, "La nueva aprobación debe continuar después de las dos históricas");
        await new ComprobantesEnDisco(Directorio).GenerarAsync(persistida.TomarDatosDeComprobante()!);
        Exigir(Path.GetFileName(Ruta(persistida)) == "recibosautor - Migracion Model Y - 003.txt",
            "La nueva aprobación debe tener nombre legible; las anteriores conservan GUID");
        Console.WriteLine("PASS | N07 migración repetida: GUID conservados, cancelada histórica contada y siguiente número 003");
    }

    private static async Task CasosMysql()
    {
        await PrepararUsuario();
        await using (ContextoMysql e = new("normal"))
        {
            await e.CrearModelo();
            DatosDeComprobante? emitido = null;
            e.Generador.Accion = async (datos, token) =>
            {
                emitido = datos;
                await e.Disco.GenerarAsync(datos, token);
            };
            Reserva r = await e.Aprobar();
            Exigir(emitido == r.TomarDatosDeComprobante(), "La primera generación debe usar exactamente las fechas persistidas");
            Exigir(r.FechaAprobacion == r.UltimaActualizacion && r.FechaAprobacion >= r.FechaCreacion,
                "Con plazo cero, aprobación y actualización persistidas coinciden y no anteceden a la solicitud");
            VerificarTexto(r);
            string original = File.ReadAllText(Ruta(r));
            string hashOriginal = Hash(Ruta(r));
            File.Delete(Ruta(r));
            await e.Servicio.RecuperarComprobantesAsync();
            Exigir(File.ReadAllText(Ruta(r)) == original && Hash(Ruta(r)) == hashOriginal,
                "El TXT original y el recuperado deben coincidir completos y por SHA-256");
            Console.WriteLine($"PASS | original/recuperado MySQL: fecha UTC={r.FechaAprobacion:O}; SHA-256={hashOriginal}");
            Exigir(await e.Compras() == 1, "Debe existir una Compra con el estado confirmado");
            Console.WriteLine("PASS | C01 MySQL real: aprobación, snapshot UTC, Compra y TXT");
            await e.ModelosServicio.ModificarModeloAsync(new FichaDeModelo(new DatosDeModelo(e.Nombre, "precio posterior", 900, DateTime.Today.AddDays(10), ""), 2), e.Usuario);
            File.Delete(Ruta(r));
            await e.Servicio.RecuperarComprobantesAsync();
            VerificarTexto(r);
            Console.WriteLine("PASS | C06 MySQL real: recuperación conserva precio de aprobación después de modificar modelo");
            await e.Servicio.CancelarReservaAsync(r.Id, e.Usuario);
            await e.ModelosServicio.EliminarModeloAsync(e.Nombre, e.Usuario);
            File.Delete(Ruta(r));
            await e.Servicio.RecuperarComprobantesAsync();
            Reserva cancelada = (await e.Reservas.BuscarAsync(r.Id))!;
            Exigir(cancelada.Estado == EstadoDeReserva.Cancelada && cancelada.ModeloId is null
                && cancelada.FechaAprobacion == r.FechaAprobacion && cancelada.PrecioAprobado == 100, "Cancelar y eliminar modelo no deben borrar aprobación");
            VerificarTexto(cancelada);
            Exigir(File.ReadAllText(Ruta(r)) == original && Hash(Ruta(r)) == hashOriginal
                && await e.Compras() == 1, "Cancelar conserva contenido y hash de la aprobación original, sin otra Compra");
            Console.WriteLine("PASS | C05/C07 MySQL real: cancelación, FK NULL y modelo eliminado preservan comprobante histórico");
            string ruta = Ruta(r);
            string hash = Hash(ruta);
            DateTime marca = File.GetLastWriteTimeUtc(ruta);
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => e.Servicio.RecuperarComprobantesAsync()));
            Exigir(Hash(ruta) == hash && File.GetLastWriteTimeUtc(ruta) == marca && await e.Compras() == 1
                && (await e.Reservas.BuscarAsync(r.Id))!.Estado == EstadoDeReserva.Cancelada,
                "La recuperación no debe modificar SQL ni reescribir un TXT válido");
            var listado = await e.Servicio.ConsultarReservasDeAsync(e.Usuario);
            var historial = await new MysqlRepositorioDeActividades(Conexiones).ListarDeAsync(Autor);
            Exigir(listado.Any(item => item.Id == r.Id && item.Estado == EstadoDeReserva.Cancelada)
                && historial.Count(item => item.Tipo == TipoActividad.Compra
                    && item.Detalle == "Se confirmó su reserva de " + e.Nombre) == 1,
                "Listado e historial deben conservar la cancelación y la Compra original");
            Console.WriteLine("PASS | C08/C10 MySQL real: seis recuperaciones concurrentes, sin otra Compra ni cambio de estado");
        }

        await using (ContextoMysql e = new("escritura"))
        {
            await e.CrearModelo();
            e.Generador.Accion = (_, _) => throw new IOException("Escritura local interrumpida (prueba)");
            Reserva r = await e.Aprobar();
            Exigir(r.Estado == EstadoDeReserva.Confirmada && await e.Compras() == 1 && !File.Exists(Ruta(r)), "El fallo de escritura deja aprobación durable");
            e.Generador.Accion = e.Disco.GenerarAsync;
            await e.Servicio.RecuperarComprobantesAsync();
            VerificarTexto(r);
            Console.WriteLine("PASS | C02/C03 MySQL real: fallo posterior al commit y recuperación sin duplicar Compra");
        }
        await ProbarPrecision();
        await NumeracionComprobantesTests.Mysql(Conexiones, Directorio);
        await ProbarRollback();
        await ProbarInterrupcion();
        await ProbarPendientes();
        await ProbarUltimaUnidad();
        await ProbarUsuarioHistorico();
        Console.WriteLine("PASS | comprobantes MySQL real y regresión focalizada completos");
    }

    private static async Task ProbarPrecision()
    {
        Directory.CreateDirectory(Environment.GetEnvironmentVariable("H04_DIRECTORIO")!);
        await using (ContextoMysql e = new("precision_servicio"))
        {
            await e.CrearModelo();
            DatosDeComprobante? emitido = null;
            e.Generador.Accion = async (datos, token) =>
            {
                emitido = datos;
                await e.Disco.GenerarAsync(datos, token);
            };
            Reserva r = await e.Aprobar();
            Exigir(emitido == r.TomarDatosDeComprobante() && r.FechaAprobacion == r.UltimaActualizacion
                && r.FechaAprobacion >= r.FechaCreacion, "El servicio usa la aprobación persistida sin invertir solicitud y confirmación");
            string ruta = Ruta(r);
            string original = File.ReadAllText(ruta);
            string hash = Hash(ruta);
            VerificarTexto(r);
            File.Delete(ruta);
            await e.Servicio.RecuperarComprobantesAsync();
            Exigir(File.ReadAllText(ruta) == original && Hash(ruta) == hash && await e.Compras() == 1,
                "Servicio real: original y recuperado coinciden en contenido y SHA-256, sin otra Compra");
            Console.WriteLine($"PASS | servicio MySQL original/recuperado: fecha UTC={r.FechaAprobacion:O}; SHA-256={hash}");
        }
        DateTime[] limites =
        {
            new(2026, 10, 23, 6, 1, 2, DateTimeKind.Utc),
            new(2026, 10, 23, 6, 1, 59, DateTimeKind.Utc),
            new(2026, 10, 23, 6, 59, 59, DateTimeKind.Utc),
            new(2026, 10, 23, 23, 59, 59, DateTimeKind.Utc)
        };
        foreach (DateTime limite in limites)
        foreach (int milisegundos in new[] { 100, 499, 500, 501, 900, 999 })
        {
            await using ContextoMysql e = new("precision", plazo: TimeSpan.FromHours(1));
            await e.CrearModelo();
            // Filas nuevas y aisladas: inyecta la fracción al guardar, sin cambiar el reloj del dominio.
            DateTime fecha = limite.AddMilliseconds(milisegundos);
            Reserva pendiente = Reserva.Restaurar(Guid.NewGuid(), Autor, null, e.Nombre,
                EstadoDeReserva.Pendiente, limite.AddSeconds(-2), limite.AddSeconds(-2), precioReservado: 100);
            await e.Reservas.AgregarAsync(pendiente, Actividad.ReservaCreada(e.Nombre));
            pendiente.Confirmar();
            Reserva aprobacion = Reserva.Restaurar(pendiente.Id, Autor, null, e.Nombre,
                pendiente.Estado, pendiente.FechaCreacion, fecha, pendiente.PrecioAprobado, fecha,
                precioReservado: pendiente.PrecioReservado);
            await e.Reservas.ActualizarEstadoAsync(aprobacion, Actividad.Compra(e.Nombre));
            Reserva persistida = (await e.Reservas.BuscarAsync(aprobacion.Id))!;
            DateTime esperada = milisegundos >= 500 ? limite.AddSeconds(1) : limite;
            await using (MySqlConnection conexion = await Conexiones.AbrirAsync())
            await using (MySqlCommand comando = new("SELECT fecha_aprobacion FROM reservas WHERE id=@id", conexion))
            {
                comando.Parameters.AddWithValue("@id", aprobacion.Id.ToString());
                DateTime sql = (DateTime)(await comando.ExecuteScalarAsync())!;
                Exigir(sql == esperada && persistida.FechaAprobacion == sql
                    && persistida.FechaAprobacion?.Kind == DateTimeKind.Utc
                    && persistida.UltimaActualizacion == sql, "SQL y snapshot deben usar el mismo segundo de aprobación en UTC");
            }
            // El primer TXT usa la lectura posterior al commit, igual que el servicio.
            await e.Disco.GenerarAsync(persistida.TomarDatosDeComprobante()!);
            VerificarTexto(persistida);
            string ruta = Ruta(persistida);
            string original = File.ReadAllText(ruta);
            string hash = Hash(ruta);
            File.Delete(ruta);
            await e.Servicio.RecuperarComprobantesAsync();
            VerificarTexto(persistida);
            Exigir(File.ReadAllText(ruta) == original && Hash(ruta) == hash && await e.Compras() == 1,
                "Las fracciones y los límites deben recuperar el contenido completo y SHA-256 originales sin otra Compra");
            Console.WriteLine($"PASS | precisión MySQL {fecha:O} -> {persistida.FechaAprobacion:O}; original/recuperado SHA-256={hash}");
        }
    }

    private static async Task ProbarRollback()
    {
        await using ContextoMysql e = new("rollback", plazo: TimeSpan.FromHours(1));
        await e.CrearModelo();
        Guid id = await e.Servicio.SolicitarReservaAsync(e.Nombre, e.Usuario);
        Reserva r = (await e.Reservas.BuscarAsync(id))!;
        r.Confirmar();
        await Sql("CREATE TRIGGER recibos_falla_compra BEFORE INSERT ON actividades FOR EACH ROW BEGIN " +
            "IF NEW.tipo='Compra' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Compra rechazada para probar rollback'; END IF; END");
        try
        {
            bool fallo = false;
            try { await e.Reservas.ActualizarEstadoAsync(r, Actividad.Compra(e.Nombre)); }
            catch (MySqlException error) when (error.Number == 1644) { fallo = true; }
            Reserva persistida = (await e.Reservas.BuscarAsync(id))!;
            Exigir(fallo && persistida.Estado == EstadoDeReserva.Pendiente && persistida.PrecioAprobado is null
                && persistida.FechaAprobacion is null && await e.Compras() == 0, "Estado, snapshot y Compra deben ser una sola transacción");
        }
        finally { await Sql("DROP TRIGGER recibos_falla_compra"); }
        await e.Servicio.CancelarReservaAsync(id,e.Usuario);
        Console.WriteLine("PASS | transacción MySQL: fallo de Compra revierte estado y snapshot juntos");
    }

    private static async Task ProbarInterrupcion()
    {
        await using ContextoMysql e = new("interrupcion", plazo: TimeSpan.FromHours(1));
        await e.CrearModelo();
        Guid id = await e.Servicio.SolicitarReservaAsync(e.Nombre,e.Usuario);
        string marcador = Path.Combine(Directorio,"..","ventana-comprobante.txt");
        ProcessStartInfo inicio = new("dotnet") { RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false };
        inicio.ArgumentList.Add(typeof(ComprobantesMysqlTests).Assembly.Location);
        inicio.ArgumentList.Add("--comprobantes-interrupcion");
        using Process hijo=Process.Start(inicio) ?? throw new Exception("No se inició proceso de prueba");
        Task<string> salida=hijo.StandardOutput.ReadToEndAsync();
        Task<string> errores=hijo.StandardError.ReadToEndAsync();
        try
        {
            Stopwatch tiempo=Stopwatch.StartNew();
            while(!File.Exists(marcador) && !hijo.HasExited && tiempo.Elapsed<TimeSpan.FromSeconds(20)) await Task.Delay(25);
            Exigir(File.Exists(marcador), "No se alcanzó el intervalo posterior al commit");
            hijo.Kill(entireProcessTree:true);
            await hijo.WaitForExitAsync();
        }
        finally
        {
            if(!hijo.HasExited) { hijo.Kill(entireProcessTree:true); await hijo.WaitForExitAsync(); }
            await salida; await errores;
        }
        Reserva r=(await e.Reservas.BuscarAsync(id))!;
        Exigir(r.Estado==EstadoDeReserva.Confirmada && r.PrecioAprobado==100 && r.FechaAprobacion is not null
            && !File.Exists(Ruta(r)) && await e.Compras()==1,"El proceso debe interrumpirse después del commit y antes del archivo");
        await e.Servicio.RecuperarComprobantesAsync();
        VerificarTexto(r);
        Exigir(await e.Compras()==1,"La recuperación no debe volver a confirmar");
        File.Delete(marcador);
        Console.WriteLine("PASS | C04 MySQL real: proceso terminado después del commit; otro servicio recupera el TXT");
    }

    private static async Task WorkerInterrumpible()
    {
        await using ContextoMysql e=new("worker");
        e.Generador.Accion=(_,token)=>
        {
            File.WriteAllText(Path.Combine(Directorio,"..","ventana-comprobante.txt"),"commit completado");
            return Task.Delay(Timeout.Infinite,token);
        };
        await e.Servicio.ReprogramarPendientesAsync();
        await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromHours(1));
    }

    private static async Task ProbarPendientes()
    {
        Guid pendiente;
        string nombre;
        await using (ContextoMysql anterior=new("pendiente",plazo:TimeSpan.FromHours(1)))
        {
            nombre=anterior.Nombre;
            await anterior.CrearModelo();
            pendiente=await anterior.Servicio.SolicitarReservaAsync(nombre,anterior.Usuario);
        }
        await using ContextoMysql nuevo=new("reinicio");
        await nuevo.Servicio.ReprogramarPendientesAsync();
        await nuevo.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(3));
        Reserva r=(await nuevo.Reservas.BuscarAsync(pendiente))!;
        Exigir(r.Estado==EstadoDeReserva.Confirmada && r.NombreModelo==nombre,"El reinicio debe reprogramar la pendiente");
        VerificarTexto(r);
        await using ContextoMysql cancelar=new("cancelar",plazo:TimeSpan.FromHours(1));
        await cancelar.CrearModelo();
        Guid id=await cancelar.Servicio.SolicitarReservaAsync(cancelar.Nombre,cancelar.Usuario);
        await cancelar.Servicio.CancelarReservaAsync(id,cancelar.Usuario);
        await cancelar.Servicio.RecuperarComprobantesAsync();
        Reserva cancelada=(await cancelar.Reservas.BuscarAsync(id))!;
        Exigir(cancelada.TomarDatosDeComprobante() is null && cancelada.NumeroComprobante is null && await cancelar.Compras()==0
            && !File.Exists(Ruta(cancelada)),"Cancelar Pendiente no debe crear comprobante");
        Console.WriteLine("PASS | regresión MySQL: reinicio de Pendiente y cancelación efectiva sin Compra ni TXT");
    }

    private static async Task ProbarUltimaUnidad()
    {
        foreach (int clientes in new[] { 2, 5, 20 })
        for (int ronda = 1; ronda <= 3; ronda++)
        {
            await using ContextoMysql e = new("stock");
            await e.CrearModelo(stock: 1);
            Guid[] ids = await Task.WhenAll(Enumerable.Range(0, clientes).Select(_ => e.Servicio.SolicitarReservaAsync(e.Nombre, e.Usuario)));
            await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(3));
            Reserva[] reservas = await Task.WhenAll(ids.Select(async id => (await e.Reservas.BuscarAsync(id))!));
            Exigir(reservas.Count(r => r.Estado == EstadoDeReserva.Confirmada) == 1
                && reservas.Count(r => r.Estado == EstadoDeReserva.Rechazada) == clientes - 1 && await e.Compras() == 1,
                "La concurrencia no debe sobrepasar el stock");
            Exigir(reservas.Where(r => r.Estado == EstadoDeReserva.Rechazada).All(r => !File.Exists(Ruta(r))), "Una Rechazada no genera comprobante");
            Console.WriteLine($"PASS | regresión MySQL: {clientes} clientes, ronda {ronda}, una Compra y {clientes - 1} rechazos");
        }
    }

    private static async Task ProbarProgreso()
    {
        await PrepararUsuario();
        await using ContextoMysql e = new("progreso");
        await e.CrearModelo(stock: 15);
        VehiculoModelo modelo = (await new MysqlRepositorioDeModelos(Conexiones).BuscarPorNombreAsync(e.Nombre))!;
        async Task<Reserva> Aprobar(int indice)
        {
            Guid id = Guid.Parse($"00000000-0000-0000-0001-{indice:D12}");
            DateTime fecha = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
            Reserva r = Reserva.Restaurar(id, Autor, modelo.Id, e.Nombre, EstadoDeReserva.Pendiente, fecha, fecha, precioReservado: 100);
            await e.Reservas.AgregarAsync(r, Actividad.ReservaCreada(e.Nombre));
            r.Confirmar();
            await e.Reservas.ActualizarEstadoAsync(r, Actividad.Compra(e.Nombre));
            return (await e.Reservas.BuscarAsync(id))!;
        }
        List<Reserva> filas = new();
        for (int indice = 1; indice <= 10; indice++) filas.Add(await Aprobar(indice));
        await e.Servicio.CancelarReservaAsync(filas[0].Id, e.Usuario);
        Dictionary<Guid, string> originales = new();
        foreach (Reserva r in filas)
        {
            await e.Disco.GenerarAsync(r.TomarDatosDeComprobante()!);
            originales.Add(r.Id, Hash(Ruta(r)));
        }
        var validos = filas.Take(6).Select(r => (Ruta: Ruta(r), Fecha: File.GetLastWriteTimeUtc(Ruta(r)))).ToArray();
        foreach (Reserva r in filas.Skip(6)) File.Delete(Ruta(r));
        // El resto de las suites puede haber completado una vuelta anterior: este escenario empieza
        // sin cursor, en su directorio y base descartables, para reproducir el prefijo lento.
        File.Delete(Path.Combine(Directorio, RecuperacionDeComprobantes.NombreDeArchivo));
        for (int ciclo = 1; ciclo <= 3; ciclo++)
        {
            string negocio = await SnapshotSql();
            ComprobantesEnDisco disco = new(Directorio);
            int examinados = 0;
            int antes = filas.Count(r => File.Exists(Ruta(r)));
            HashSet<Guid> lentos = filas.Select(r => r.Id).ToHashSet();
            GeneradorDelegado generador = new(async (d, t) =>
            {
                examinados++;
                if (lentos.Contains(d.IdReserva)) await Task.Delay(TimeSpan.FromSeconds(1), t);
                await disco.GenerarAsync(d, t);
            }, Directorio);
            ServicioDeReservas servicio = new(new MysqlRepositorioDeReservas(Conexiones), new MysqlRepositorioDeModelos(Conexiones),
                new CandadoGlobal(), generador, TimeSpan.Zero, CancellationToken.None);
            Stopwatch reloj = Stopwatch.StartNew();
            await servicio.RecuperarComprobantesAsync();
            Exigir(await SnapshotSql() == negocio, "Todas las filas de usuarios, modelos, reservas, actividades y secuencias deben permanecer idénticas");
            Exigir(reloj.Elapsed < TimeSpan.FromSeconds(7), "El arranque continúa acotado");
            int despues = filas.Count(r => File.Exists(Ruta(r)));
            Console.WriteLine($"PASS | progreso MySQL ciclo {ciclo}: examinados={examinados}, recuperados={despues - antes}, " +
                $"pendientes={filas.Count - despues}, ms={reloj.ElapsedMilliseconds}, " +
                $"cursor={await File.ReadAllTextAsync(Path.Combine(Directorio, RecuperacionDeComprobantes.NombreDeArchivo))}; SQL idéntico");
            if (ciclo == 1)
            {
                // Una nueva aprobación ordena antes del cursor. Debe entrar al volver al principio.
                Reserva nueva = await Aprobar(0);
                Exigir(nueva.NumeroComprobante == 11, "La aprobación concurrente al avance continúa la secuencia");
                filas.Add(nueva);
                await disco.GenerarAsync(nueva.TomarDatosDeComprobante()!);
                originales.Add(nueva.Id, Hash(Ruta(nueva)));
                File.Delete(Ruta(nueva));
            }
        }
        Exigir(filas.All(r => File.Exists(Ruta(r)) && Hash(Ruta(r)) == originales[r.Id])
            && validos.All(v => File.GetLastWriteTimeUtc(v.Ruta) == v.Fecha), "Se recuperan todos con SHA-256 histórico y sin reescribir los válidos");
        Reserva siguiente = await e.Aprobar();
        Exigir(siguiente.NumeroComprobante == 12 && await e.Compras() == 12, "Recuperar no consume números ni duplica compras");

        // Una consulta bloqueada se cancela de verdad en MySQL; no se confunde con un error de archivo.
        string cursorAntes = await File.ReadAllTextAsync(Path.Combine(Directorio, RecuperacionDeComprobantes.NombreDeArchivo));
        await using (MySqlConnection bloqueo = await Conexiones.AbrirAsync())
        {
            await using MySqlCommand cerrar = new("LOCK TABLES reservas WRITE", bloqueo);
            await cerrar.ExecuteNonQueryAsync();
            try
            {
                using CancellationTokenSource cierre = new(TimeSpan.FromMilliseconds(150));
                await Pruebas.Excepcion<OperationCanceledException>(() => e.Servicio.RecuperarComprobantesAsync(cierre.Token));
            }
            finally
            {
                await using MySqlCommand abrir = new("UNLOCK TABLES", bloqueo);
                await abrir.ExecuteNonQueryAsync();
            }
        }
        Exigir(await File.ReadAllTextAsync(Path.Combine(Directorio, RecuperacionDeComprobantes.NombreDeArchivo)) == cursorAntes,
            "Cancelar la consulta no avanza un recorrido que no empezó");
        File.Delete(Ruta(filas[0]));
        string antesDeVolver = await SnapshotSql();
        await new ServicioDeReservas(new MysqlRepositorioDeReservas(Conexiones), new MysqlRepositorioDeModelos(Conexiones),
            new CandadoGlobal(), new ComprobantesEnDisco(Directorio), TimeSpan.Zero, CancellationToken.None).RecuperarComprobantesAsync();
        Exigir(Hash(Ruta(filas[0])) == originales[filas[0].Id] && await SnapshotSql() == antesDeVolver,
            "La siguiente vuelta recupera una aprobación cancelada sin cambiar negocio");
        await ProbarInterrupcionDelCursor(filas[0]);
        Console.WriteLine("PASS | progreso MySQL: nuevas aprobaciones, numeración 012, cancelación SQL real, vuelta completa y snapshots SQL íntegros");
    }

    private static async Task PublicarAntesDelCursor(Guid id)
    {
        Reserva reserva = (await new MysqlRepositorioDeReservas(Conexiones).BuscarAsync(id))!;
        ComprobantesEnDisco disco = new(Directorio);
        await new RecuperacionDeComprobantes(Directorio).EjecutarAsync(new[] { reserva.TomarDatosDeComprobante()! }, async (d, t) =>
        {
            await disco.GenerarAsync(d, t);
            await File.WriteAllTextAsync(Path.Combine(Directorio, "..", "publicacion-lista.txt"), "archivo publicado, cursor anterior", t);
            await Task.Delay(Timeout.Infinite, t);
        }, CancellationToken.None);
    }

    private static async Task ProbarInterrupcionDelCursor(Reserva reserva)
    {
        string marcador = Path.Combine(Directorio, "..", "publicacion-lista.txt");
        string cursor = Path.Combine(Directorio, RecuperacionDeComprobantes.NombreDeArchivo);
        string posicion = await File.ReadAllTextAsync(cursor);
        string negocio = await SnapshotSql();
        string hash = Hash(Ruta(reserva));
        File.Delete(Ruta(reserva));
        ProcessStartInfo inicio = new("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        inicio.ArgumentList.Add(typeof(ComprobantesMysqlTests).Assembly.Location);
        inicio.ArgumentList.Add("--comprobantes-publicacion-interrumpida");
        inicio.ArgumentList.Add(reserva.Id.ToString());
        using Process hijo = Process.Start(inicio) ?? throw new Exception("No se inició el publicador de prueba");
        Task<string> salida = hijo.StandardOutput.ReadToEndAsync();
        Task<string> errores = hijo.StandardError.ReadToEndAsync();
        try
        {
            Stopwatch reloj = Stopwatch.StartNew();
            while (!File.Exists(marcador) && !hijo.HasExited && reloj.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(25);
            Exigir(File.Exists(marcador), "No se alcanzó la publicación anterior al cursor");
            hijo.Kill(entireProcessTree: true);
            await hijo.WaitForExitAsync();
        }
        finally
        {
            if (!hijo.HasExited) { hijo.Kill(entireProcessTree: true); await hijo.WaitForExitAsync(); }
            await salida;
            await errores;
            File.Delete(marcador);
        }
        DateTime fecha = File.GetLastWriteTimeUtc(Ruta(reserva));
        Exigir(await File.ReadAllTextAsync(cursor) == posicion, "La interrupción debe conservar el cursor anterior");
        await new ServicioDeReservas(new MysqlRepositorioDeReservas(Conexiones), new MysqlRepositorioDeModelos(Conexiones),
            new CandadoGlobal(), new ComprobantesEnDisco(Directorio), TimeSpan.Zero, CancellationToken.None).RecuperarComprobantesAsync();
        Exigir(Hash(Ruta(reserva)) == hash && File.GetLastWriteTimeUtc(Ruta(reserva)) == fecha && await SnapshotSql() == negocio,
            "Repetir después de morir entre publicación y cursor no reescribe ni modifica negocio");
        Console.WriteLine("PASS | proceso terminado entre archivo y cursor: reanudación idempotente y SQL íntegro");
    }

    private static async Task<string> SnapshotSql()
    {
        StringBuilder filas = new();
        await using MySqlConnection conexion = await Conexiones.AbrirAsync();
        foreach (var tabla in new[] { ("usuarios", "nombre"), ("modelos", "id"), ("reservas", "id"),
                     ("actividades", "id"), ("secuencias_comprobantes", "usuario,nombre_modelo") })
        {
            filas.AppendLine(tabla.Item1);
            await using MySqlCommand consulta = new($"SELECT * FROM {tabla.Item1} ORDER BY {tabla.Item2}", conexion);
            await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
            while (await lector.ReadAsync())
            {
                for (int i = 0; i < lector.FieldCount; i++)
                {
                    object valor = lector.GetValue(i);
                    string texto = valor is byte[] bytes ? Convert.ToHexString(bytes)
                        : valor is DateTime fecha ? fecha.ToString("O", CultureInfo.InvariantCulture)
                        : Convert.ToString(valor, CultureInfo.InvariantCulture) ?? "NULL";
                    filas.Append(texto.Length).Append(':').Append(texto);
                }
                filas.AppendLine();
            }
        }
        return filas.ToString();
    }

    private static async Task ProbarUsuarioHistorico()
    {
        Usuario historico=Usuario.Restaurar("antiguo/x",new Credencial("clave123"));
        await new MysqlRepositorioDeUsuarios(Conexiones).AgregarAsync(historico);
        await using ContextoMysql e=new("historico",usuario:historico);
        await e.CrearModelo();
        Reserva r=await e.Aprobar();
        string ruta=Ruta(r);
        Exigir(Path.GetFileName(Path.GetDirectoryName(ruta))=="antiguo%002Fx" && File.ReadAllText(ruta).Contains("Usuario: antiguo/x"),"La identidad histórica debe conservarse con carpeta segura");
        Console.WriteLine("PASS | C13 MySQL real: usuario histórico con separador usa carpeta escapada");
    }

    private static async Task SembrarDocker()
    {
        List<string> ids=new();
        foreach(bool cancelar in new[]{false,true})
        {
            await using ContextoMysql e=new(cancelar?"docker_cancelada":"docker_confirmada");
            await e.CrearModelo();
            e.Generador.Accion=(_,_)=>throw new IOException("Comprobante pendiente para comprobar arranque real");
            Reserva r=await e.Aprobar();
            if(cancelar)
            {
                await e.Servicio.CancelarReservaAsync(r.Id,e.Usuario);
                await e.ModelosServicio.EliminarModeloAsync(e.Nombre,e.Usuario);
            }
            ids.Add(r.Id.ToString());
        }
        File.WriteAllLines(Marcas,ids);
        Console.WriteLine("PASS | C11/C12 preparados: aprobaciones sin TXT, una cancelada con modelo eliminado");
    }

    private static async Task VerificarDocker()
    {
        string[] ids=File.ReadAllLines(Marcas);
        List<string> hashes=new();
        foreach(string id in ids)
        {
            Reserva r=(await new MysqlRepositorioDeReservas(Conexiones).BuscarAsync(Guid.Parse(id)))!;
            VerificarTexto(r);
            hashes.Add(Hash(Ruta(r)));
        }
        string fichero=Marcas+".hashes";
        if(File.Exists(fichero)) Exigir(File.ReadAllLines(fichero).SequenceEqual(hashes),"Reinicio/recreación deben mantener idénticos comprobantes");
        else File.WriteAllLines(fichero,hashes);
        Exigir(!Directory.EnumerateFiles(Directorio,"*.tmp",SearchOption.AllDirectories).Any(),"No debe quedar un temporal incompleto después de recuperar");
        Console.WriteLine("PASS | C11/C12 Docker real: dos TXT auténticos, SQL persistido y hashes conservados");
    }

    private static async Task QuitarUno()
    {
        Guid id=Guid.Parse(File.ReadAllLines(Marcas)[0]);
        Reserva r=(await new MysqlRepositorioDeReservas(Conexiones).BuscarAsync(id))!;
        string ruta=Ruta(r);
        Exigir(File.Exists(Marcas+".hashes") && File.Exists(ruta),"Solo se elimina la copia de prueba ya verificada");
        File.Delete(ruta);
        File.WriteAllText(ruta+".tmp","temporal interrumpido");
        Console.WriteLine("Preparación C12: falta un TXT y queda su temporal antes de recrear contenedores");
    }

    private static async Task ProbarSoloLectura()
    {
        string directorio = Environment.GetEnvironmentVariable("H04_DIRECTORIO")!;
        ComprobantesEnDisco disco = new(directorio);
        bool fallo = false;
        try
        {
            await disco.GenerarAsync(new DatosDeComprobante(Guid.NewGuid(), Autor, "modelo", 100,
                DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { fallo = true; }
        Exigir(fallo && !Directory.EnumerateFiles(directorio, "*.txt", SearchOption.AllDirectories).Any(),
            "El bind mount de solo lectura debe impedir la creación, sin un TXT parcial");
        Console.WriteLine("PASS | C02 Linux Docker real: bind mount de comprobantes de solo lectura impide escritura");
    }

    private static string Ruta(string usuario,Guid id)=>Path.Combine(Directorio,usuario,id+".txt");
    private static string Ruta(Reserva r) => new ComprobantesEnDisco(Directorio).RutaDe(r.TomarDatosDeComprobante()
        ?? new DatosDeComprobante(r.Id, r.NombreSolicitante, r.NombreModelo, 0, r.FechaCreacion, r.FechaCreacion));
    private static string Hash(string ruta)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ruta)));
    private static void VerificarTexto(Reserva r)
    {
        string texto=File.ReadAllText(Ruta(r));
        Exigir(r.PrecioAprobado==100 && r.FechaAprobacion?.Kind==DateTimeKind.Utc
            && texto.Contains("Precio: 100.00") && texto.Contains(r.Id.ToString()) && texto.Contains(r.NombreModelo),"El archivo debe corresponder a la aprobación persistida");
        ComprobantesTests.VerificarFechaDeConfirmacion(texto, r.FechaAprobacion!.Value);
    }
    private static void Exigir(bool cumple,string mensaje)=>Pruebas.Exigir(cumple,mensaje);
    private static async Task Sql(string sql,params (string Nombre,object Valor)[] parametros)
    {
        await using MySqlConnection conexion=await Conexiones.AbrirAsync();
        await using MySqlCommand comando=new(sql,conexion);
        foreach(var parametro in parametros) comando.Parameters.AddWithValue(parametro.Nombre,parametro.Valor);
        await comando.ExecuteNonQueryAsync();
    }

    private sealed class ContextoMysql:IAsyncDisposable
    {
        public string Nombre {get;}
        public Usuario Usuario {get;}
        public MysqlRepositorioDeReservas Reservas {get;}=new(Conexiones);
        public ServicioDeReservas Servicio {get;}
        public ServicioDeModelos ModelosServicio {get;}
        public ComprobantesEnDisco Disco {get;}=new(Directorio);
        public GeneradorDelegado Generador {get;}
        private readonly CancellationTokenSource _apagado=new();
        public ContextoMysql(string nombre,TimeSpan? plazo=null,Usuario? usuario=null)
        {
            Nombre="recibo_"+nombre+"_"+Guid.NewGuid().ToString("N")[..6];
            Usuario=usuario??new Usuario(Autor,"clave123");
            Generador=new(Disco.GenerarAsync,Directorio);
            CandadoGlobal candado=new();
            MysqlRepositorioDeModelos modelos=new(Conexiones);
            Servicio=new(Reservas,modelos,candado,Generador,plazo??TimeSpan.Zero,_apagado.Token);
            string imagenes=Path.GetFullPath(Environment.GetEnvironmentVariable("H04_DIRECTORIO")!);
            ModelosServicio=new(modelos,Reservas,candado,new ImagenesEnDisco(imagenes));
        }
        public Task CrearModelo(int stock=2)=>ModelosServicio.AltaDeModeloAsync(new FichaDeModelo(new DatosDeModelo(Nombre,"prueba",100,DateTime.Today.AddDays(10),""),stock),Usuario);
        public async Task<Reserva> Aprobar()
        {
            Guid id=await Servicio.SolicitarReservaAsync(Nombre,Usuario);
            await Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(3));
            return (await Reservas.BuscarAsync(id))!;
        }
        public async Task<int> Compras()
        {
            await using MySqlConnection conexion=await Conexiones.AbrirAsync();
            await using MySqlCommand comando=new("SELECT COUNT(*) FROM actividades WHERE tipo='Compra' AND detalle=@detalle",conexion);
            comando.Parameters.AddWithValue("@detalle","Se confirmó su reserva de "+Nombre);
            return Convert.ToInt32(await comando.ExecuteScalarAsync());
        }
        public async ValueTask DisposeAsync()
        {
            await _apagado.CancelAsync();
            await Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(3));
            _apagado.Dispose();
        }
    }
}
