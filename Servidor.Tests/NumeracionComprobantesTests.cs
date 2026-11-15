using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;
using Servidor.Persistencia;

internal static class NumeracionComprobantesTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("N01 cancelación y recuperación conservan número; siguiente aprobación avanza", Cancelacion);
        yield return new("N02 nombres portables, tildes y números mayores de 999", Nombres);
        yield return new("N03 comprobantes históricos conservan nombre GUID y contenido", Historicos);
    }

    private static async Task Cancelacion()
    {
        await using EscenarioDeComprobantes e = new();
        Reserva primera = await e.Aprobar();
        string ruta = e.Ruta(primera);
        string texto = await File.ReadAllTextAsync(ruta);
        await e.Servicio.CancelarReservaAsync(primera.Id, e.Usuario);
        File.Delete(ruta);
        await e.Servicio.RecuperarComprobantesAsync();
        Reserva cancelada = (await e.Reservas.BuscarAsync(primera.Id))!;
        Reserva siguiente = await e.Aprobar();
        Exigir(cancelada.NumeroComprobante == 1 && siguiente.NumeroComprobante == 2
            && e.Ruta(cancelada) == ruta && await File.ReadAllTextAsync(ruta) == texto,
            "Cancelar y recuperar no deben reutilizar ni cambiar la numeración histórica");
    }

    private static async Task Nombres()
    {
        await using EscenarioDeComprobantes e = new();
        DateTime fecha = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);
        DatosDeComprobante Datos(string modelo, long numero) => new(Guid.NewGuid(), "María", modelo, 100, fecha, fecha, numero);
        DatosDeComprobante normal = Datos("Model Y", 1);
        await e.Disco.GenerarAsync(normal);
        Exigir(Path.GetFileName(e.Disco.RutaDe(normal)) == "María - Model Y - 001.txt", "Debe conservar nombre y tildes");
        DatosDeComprobante mil = Datos("Model Y", 1000);
        await e.Disco.GenerarAsync(mil);
        Exigir(Path.GetFileName(e.Disco.RutaDe(mil)) == "María - Model Y - 1000.txt", "Tres dígitos son un mínimo");
        DatosDeComprobante[] especiales = { Datos("A/B", 1), Datos("A:B", 1), Datos("A%002FB", 1), Datos("CON", 1),
            Datos("../", 1), Datos(new string('%', 60), 1), Datos(new string('界', 60), 100000) };
        foreach (DatosDeComprobante dato in especiales) await e.Disco.GenerarAsync(dato);
        string[] rutas = especiales.Select(e.Disco.RutaDe).ToArray();
        Exigir(rutas.Distinct(StringComparer.OrdinalIgnoreCase).Count() == especiales.Length
            && rutas.All(r => Encoding.UTF8.GetByteCount(Path.GetFileName(r)) <= 210 && File.Exists(r))
            && rutas.All(r => Path.GetDirectoryName(r) == Path.GetDirectoryName(e.Disco.RutaDe(normal))),
            "Escapar y acortar no deben crear colisiones, rutas anidadas o nombres demasiado largos");
        DatosDeComprobante extremo = new(Guid.NewGuid(), new string('界', 20), new string('界', 50), 100,
            fecha, fecha, long.MaxValue);
        await e.Disco.GenerarAsync(extremo);
        Exigir(File.Exists(e.Disco.RutaDe(extremo)) && Encoding.UTF8.GetByteCount(Path.GetFileName(e.Disco.RutaDe(extremo))) <= 210,
            "El nombre definitivo debe dejar espacio al temporal incluso con Unicode y el número máximo");
    }

    private static async Task Historicos()
    {
        await using EscenarioDeComprobantes e = new();
        DatosDeComprobante antiguo = new(Guid.NewGuid(), "autor", "Model Y", 100, DateTime.UtcNow, DateTime.UtcNow);
        await e.Disco.GenerarAsync(antiguo);
        string ruta = e.Disco.RutaDe(antiguo);
        byte[] hash = SHA256.HashData(await File.ReadAllBytesAsync(ruta));
        await e.Disco.GenerarAsync(antiguo);
        Exigir(Path.GetFileName(ruta) == antiguo.IdReserva + ".txt"
            && hash.SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(ruta)))
            && Directory.EnumerateFiles(e.Directorio, "*.txt", SearchOption.AllDirectories).Count() == 1,
            "Una aprobación histórica sin número no se renombra ni se duplica");
    }

    internal static async Task Mysql(FabricaDeConexionesMysql conexiones, string directorio)
    {
        Usuario juan = new("Juancito", "clave123");
        Usuario maria = new("María", "clave123");
        MysqlRepositorioDeUsuarios usuarios = new(conexiones);
        await usuarios.AgregarAsync(juan);
        await usuarios.AgregarAsync(maria);
        MysqlRepositorioDeModelos modelos = new(conexiones);
        MysqlRepositorioDeReservas reservas = new(conexiones);
        ComprobantesEnDisco disco = new(directorio);
        CandadoGlobal candado = new();
        ServicioDeModelos altas = new(modelos, reservas, candado, new ImagenesEnDisco(Path.Combine(directorio, "..", "imagenes")));
        using CancellationTokenSource apagado = new();
        ServicioDeReservas servicio = new(reservas, modelos, candado, disco, TimeSpan.Zero, apagado.Token);
        async Task Alta(string nombre) => await altas.AltaDeModeloAsync(
            new FichaDeModelo(new DatosDeModelo(nombre, "numeración", 100, DateTime.Today.AddDays(10), ""), 50), juan);
        async Task<Reserva> Aprobar(string nombre, Usuario usuario)
        {
            Guid id = await servicio.SolicitarReservaAsync(nombre, usuario);
            await servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(5));
            Reserva r = (await reservas.BuscarAsync(id))!;
            Exigir(r.Estado == EstadoDeReserva.Confirmada, "Debe aprobar antes de comprobar su número");
            return r;
        }
        foreach (string nombre in new[] { "Model Y", "Model 3", "Peña", "Pena", "Modelo Repetido" }) await Alta(nombre);
        Reserva uno = await Aprobar("Model Y", juan);
        Reserva dos = await Aprobar("Model Y", juan);
        Reserva otra = await Aprobar("Model Y", maria);
        Reserva distinto = await Aprobar("Model 3", juan);
        Exigir(uno.NumeroComprobante == 1 && dos.NumeroComprobante == 2 && otra.NumeroComprobante == 1
            && distinto.NumeroComprobante == 1 && Path.GetFileName(disco.RutaDe(uno.TomarDatosDeComprobante()!)) == "Juancito - Model Y - 001.txt"
            && File.Exists(Path.Combine(directorio, "María", "María - Model Y - 001.txt")),
            "Las secuencias deben ser independientes por comprador y modelo");
        string rutaDos = disco.RutaDe(dos.TomarDatosDeComprobante()!);
        byte[] hash = SHA256.HashData(await File.ReadAllBytesAsync(rutaDos));
        await servicio.CancelarReservaAsync(dos.Id, juan);
        File.Delete(rutaDos);
        ServicioDeReservas reiniciado = new(new MysqlRepositorioDeReservas(conexiones), modelos, new CandadoGlobal(),
            new ComprobantesEnDisco(directorio), TimeSpan.Zero, apagado.Token);
        await reiniciado.RecuperarComprobantesAsync();
        Reserva tres = await Aprobar("Model Y", juan);
        Exigir((await reservas.BuscarAsync(dos.Id))!.NumeroComprobante == 2 && tres.NumeroComprobante == 3
            && hash.SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(rutaDos))),
            "Cancelar y recuperar desde otra instancia conserva 002 y la siguiente recibe 003");
        Exigir((await Aprobar("Peña", juan)).NumeroComprobante == 1 && (await Aprobar("Pena", juan)).NumeroComprobante == 1,
            "Modelos distintos por tilde no deben compartir secuencia");
        Reserva original = await Aprobar("Modelo Repetido", juan);
        await servicio.CancelarReservaAsync(original.Id, juan);
        await altas.EliminarModeloAsync("Modelo Repetido", juan);
        await Alta("Modelo Repetido");
        Exigir((await Aprobar("Modelo Repetido", juan)).NumeroComprobante == 2
            && (await reservas.BuscarAsync(original.Id))!.ModeloId is null,
            "Eliminar y recrear el modelo no reinicia su secuencia histórica");
        Console.WriteLine("PASS | N04 MySQL: Juancito 001/002/003, María 001, otro modelo 001, cancelación, recuperación, tildes y recreación");

        // Aísla la atomicidad del repositorio: conexiones independientes, sin compartir candado C#.
        DateTime ahora = DateTime.UtcNow;
        Reserva Pendiente(string nombre) => Reserva.Restaurar(Guid.NewGuid(), juan.NombreUsuario, null, nombre,
            EstadoDeReserva.Pendiente, ahora, ahora, precioReservado: 100);
        Reserva[] simultaneas = Enumerable.Range(0, 20).Select(_ => Pendiente("Concurrente")).ToArray();
        foreach (Reserva r in simultaneas) await reservas.AgregarAsync(r, Actividad.ReservaCreada(r.NombreModelo));
        await Task.WhenAll(simultaneas.Select(async r =>
        {
            r.Confirmar();
            await new MysqlRepositorioDeReservas(conexiones).ActualizarEstadoAsync(r, Actividad.Compra(r.NombreModelo));
        }));
        Reserva[] persistidas = await Task.WhenAll(simultaneas.Select(async r => (await reservas.BuscarAsync(r.Id))!));
        Exigir(persistidas.Select(r => r.NumeroComprobante!.Value).Order().SequenceEqual(Enumerable.Range(1, 20).Select(i => (long)i)),
            "Veinte aprobaciones concurrentes deben recibir veinte números distintos");
        await Task.WhenAll(persistidas.Take(2).Select(r => reservas.ActualizarEstadoAsync(r, null)));
        Exigir((await reservas.BuscarAsync(persistidas[0].Id))!.NumeroComprobante == persistidas[0].NumeroComprobante,
            "Actualizar otra vez la misma aprobación no asigna otro número");
        Console.WriteLine("PASS | N05 MySQL: 20 conexiones concurrentes y actualización repetida conservan unicidad e identidad");

        Reserva fallida = Pendiente("Rollback Numeracion");
        await reservas.AgregarAsync(fallida, Actividad.ReservaCreada(fallida.NombreModelo));
        await Sql(conexiones, "CREATE TRIGGER numeracion_fallo BEFORE INSERT ON actividades FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback numeracion'");
        bool fallo = false;
        try
        {
            fallida.Confirmar();
            try { await reservas.ActualizarEstadoAsync(fallida, Actividad.Compra(fallida.NombreModelo)); }
            catch (MySqlException) { fallo = true; }
        }
        finally { await Sql(conexiones, "DROP TRIGGER numeracion_fallo"); }
        Reserva restaurada = (await reservas.BuscarAsync(fallida.Id))!;
        Exigir(fallo && restaurada.Estado == EstadoDeReserva.Pendiente && restaurada.NumeroComprobante is null,
            "El fallo de Compra debe revertir estado y número");
        restaurada.Confirmar();
        await reservas.ActualizarEstadoAsync(restaurada, Actividad.Compra(restaurada.NombreModelo));
        Exigir((await reservas.BuscarAsync(restaurada.Id))!.NumeroComprobante == 1, "El rollback no debe consumir el número 001");
        Console.WriteLine("PASS | N06 MySQL: rollback conjunto de número, aprobación y Compra; reintento recibe 001");
        await apagado.CancelAsync();
        await servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(3));
    }

    internal static async Task DespuesDeReinicio(FabricaDeConexionesMysql conexiones, string directorio)
    {
        string marca = Path.Combine(directorio, "..", "estado-numeracion.txt");
        long esperado = File.Exists(marca) ? long.Parse(await File.ReadAllTextAsync(marca)) + 1 : 4;
        MysqlRepositorioDeReservas reservas = new(conexiones);
        MysqlRepositorioDeModelos modelos = new(conexiones);
        ComprobantesEnDisco disco = new(directorio);
        ServicioDeReservas servicio = new(reservas, modelos, new CandadoGlobal(), disco, TimeSpan.Zero, CancellationToken.None);
        Guid id = await servicio.SolicitarReservaAsync("Model Y", new Usuario("Juancito", "clave123"));
        await servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(5));
        Reserva r = (await reservas.BuscarAsync(id))!;
        Exigir(r.Estado == EstadoDeReserva.Confirmada && r.NumeroComprobante == esperado
            && File.Exists(Path.Combine(directorio, "Juancito", $"Juancito - Model Y - {esperado:D3}.txt")),
            "Reiniciar/recrear debe conservar el contador y continuar sin reutilizar números");
        await File.WriteAllTextAsync(marca, esperado.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Console.WriteLine($"PASS | N08 MySQL/Docker: después de arranque/reinicio/recreación la siguiente aprobación conserva la secuencia: {esperado:D3}");
    }

    private static async Task Sql(FabricaDeConexionesMysql conexiones, string sql)
    {
        await using MySqlConnection conexion = await conexiones.AbrirAsync();
        await using MySqlCommand comando = new(sql, conexion);
        await comando.ExecuteNonQueryAsync();
    }

    private static void Exigir(bool cumple, string mensaje) => Pruebas.Exigir(cumple, mensaje);
}
