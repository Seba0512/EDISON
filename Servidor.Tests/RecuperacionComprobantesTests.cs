using System.Diagnostics;
using System.Security.Cryptography;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;

internal static class RecuperacionComprobantesTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("recuperación avanza entre tres reinicios con diez archivos y cinco segundos", ProgresoEntreReinicios, SegundosMaximos: 25);
        yield return new("un comprobante que agota todo el presupuesto cede el turno y vuelve a revisarse", ElementoLento);
        yield return new("un intento interrumpido después de avanzar recibe el presupuesto completo", IntentoInterrumpido);
        yield return new("recorrido circular incluye nuevas aprobaciones y admite cursor eliminado", CambiosDelConjunto);
        yield return new("cursor corrupto y temporal interrumpido permiten recuperar el recorrido", CursorCorrupto);
        yield return new("fallo al publicar el cursor conserva comprobantes y permite reintentar", PublicacionDelCursorFallida);
        yield return new("cursor sin permiso de lectura se informa sin confundirlo con uno ausente", LecturaDelCursorFallida, true);
        yield return new("fallo de escritura del cursor conserva la posición anterior", EscrituraDelCursorFallida, true);
        yield return new("errores individuales no impiden otros comprobantes ni sobrescriben alterados", ErroresIndividuales);
        yield return new("cancelación de recuperación espera la operación y permite continuar después", Cancelacion);
        yield return new("un fallo de guardado durante el cierre se informa y conserva la cancelación", CancelacionConFalloDeCursor);
        yield return new("recuperaciones concurrentes esperan sin bloquear la resolución ni la cancelación", Concurrencia);
        yield return new("base vacía y limpieza retiran el cursor sin retirar la marca de ejecución", CicloVacioYLimpieza);
        yield return new("última unidad con dos, cinco y veinte solicitantes en rondas repetidas", UltimaUnidad);
        yield return new("resolución reintenta un fallo transitorio sin duplicar Compra ni número", ReintentoDeResolucion, SegundosMaximos: 20);
    }

    private static Guid Id(int numero) => Guid.Parse($"00000000-0000-0000-0000-{numero:D12}");
    private static DatosDeComprobante Datos(int numero) => new(Id(numero), "autor", "Modelo recibo", 100,
        new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 10, 1, 0, 0, 30, DateTimeKind.Utc), numero + 1);
    private static string Cursor(string carpeta) => Path.Combine(carpeta, RecuperacionDeComprobantes.NombreDeArchivo);
    private static string Hash(string archivo) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivo)));
    private static void Exigir(bool condicion, string mensaje) => Pruebas.Exigir(condicion, mensaje);

    private static async Task ProgresoEntreReinicios()
    {
        await using EscenarioDeComprobantes e = new(stock: 10);
        Reserva[] filas = Enumerable.Range(1, 10).Select(i =>
        {
            DatosDeComprobante d = Datos(i);
            return Reserva.Restaurar(d.IdReserva, d.NombreSolicitante, 42, d.NombreModelo,
                EstadoDeReserva.Confirmada, d.FechaSolicitud, d.FechaAprobacion, d.Precio, d.FechaAprobacion, d.NumeroComprobante,
                d.Precio);
        }).ToArray();
        foreach (Reserva r in filas) await e.Reservas.AgregarAsync(r, Actividad.ReservaCreada(r.NombreModelo));
        foreach (Reserva r in filas.Take(6)) await e.Disco.GenerarAsync(r.TomarDatosDeComprobante()!);
        var originales = filas.Take(6).Select(r => (Ruta: e.Ruta(r), Hash: Hash(e.Ruta(r)), Fecha: File.GetLastWriteTimeUtc(e.Ruta(r)))).ToArray();
        for (int ciclo = 1; ciclo <= 3; ciclo++)
        {
            // Recrea también repositorio, generador, candados y servicio: solo sobreviven disco y filas.
            ReservasEnPrueba repositorio = new();
            foreach (Reserva r in filas) await repositorio.AgregarAsync(r, Actividad.ReservaCreada(r.NombreModelo));
            ComprobantesEnDisco disco = new(e.Directorio);
            int examinados = 0;
            int antes = filas.Count(r => File.Exists(e.Ruta(r)));
            GeneradorDelegado generador = new(async (d, t) =>
            {
                examinados++;
                await Task.Delay(TimeSpan.FromSeconds(1), t);
                await disco.GenerarAsync(d, t);
            }, e.Directorio);
            ServicioDeReservas servicio = new(repositorio, e.Modelos, new CandadoGlobal(), generador, TimeSpan.Zero, CancellationToken.None);
            Stopwatch reloj = Stopwatch.StartNew();
            await servicio.RecuperarComprobantesAsync();
            int despues = filas.Count(r => File.Exists(e.Ruta(r)));
            Console.WriteLine($"Ciclo {ciclo}: examinados={examinados}, recuperados={despues - antes}, pendientes={10 - despues}, " +
                $"cursor={await File.ReadAllTextAsync(Cursor(e.Directorio))}, ms={reloj.ElapsedMilliseconds}");
            Exigir(reloj.Elapsed < TimeSpan.FromSeconds(7), "Se conserva el límite cooperativo de arranque y el guardado breve");
            Exigir(repositorio.Compras == 0 && repositorio.Actualizaciones == 0, "Recuperar no debe escribir negocio");
        }
        Exigir(filas.All(r => File.Exists(e.Ruta(r))), "Los diez comprobantes deben alcanzarse después de recrear los servicios");
        Exigir(originales.All(a => Hash(a.Ruta) == a.Hash && File.GetLastWriteTimeUtc(a.Ruta) == a.Fecha), "No se reescriben los archivos válidos");
        foreach (Reserva r in filas.Skip(6))
        {
            string contenido = File.ReadAllText(e.Ruta(r));
            File.Delete(e.Ruta(r));
            await e.Disco.GenerarAsync(r.TomarDatosDeComprobante()!);
            Exigir(File.ReadAllText(e.Ruta(r)) == contenido, "La recuperación debe conservar nombre y snapshot completo");
        }
    }

    private static async Task ElementoLento()
    {
        using CarpetaRecuperacion e = new();
        DatosDeComprobante[] datos = { Datos(1), Datos(2), Datos(3) };
        using CancellationTokenSource limite = new(TimeSpan.FromMilliseconds(80));
        await Pruebas.Excepcion<OperationCanceledException>(() => new RecuperacionDeComprobantes(e.Ruta)
            .EjecutarAsync(datos, (_, t) => Task.Delay(Timeout.Infinite, t), limite.Token));
        Exigir(await File.ReadAllTextAsync(Cursor(e.Ruta)) == Id(1).ToString(), "El intento cancelado debe ceder después de terminar");
        List<Guid> vistos = new();
        ComprobantesEnDisco disco = new(e.Ruta);
        await new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, async (d, t) =>
        {
            vistos.Add(d.IdReserva);
            await disco.GenerarAsync(d, t);
        }, CancellationToken.None);
        Exigir(vistos.SequenceEqual(new[] { Id(2), Id(3), Id(1) }) && datos.All(d => File.Exists(disco.RutaDe(d))),
            "El lento no excluye a posteriores y también recibe otro intento");
    }

    private static async Task IntentoInterrumpido()
    {
        using CarpetaRecuperacion e = new();
        DatosDeComprobante[] datos = { Datos(1), Datos(2) };
        using CancellationTokenSource limite = new();
        await Pruebas.Excepcion<OperationCanceledException>(() => new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, (d, t) =>
        {
            if (d.IdReserva == Id(1)) return Task.CompletedTask;
            limite.Cancel();
            return Task.FromCanceled(t);
        }, limite.Token));
        Exigir(await File.ReadAllTextAsync(Cursor(e.Ruta)) == Id(1).ToString(), "No se salta el interrumpido cuando otros consumieron el presupuesto");
        List<Guid> vistos = new();
        await new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, (d, _) => { vistos.Add(d.IdReserva); return Task.CompletedTask; }, CancellationToken.None);
        Exigir(vistos.SequenceEqual(new[] { Id(2), Id(1) }), "El siguiente intento comienza por el interrumpido");
    }

    private static async Task CambiosDelConjunto()
    {
        using CarpetaRecuperacion e = new();
        await File.WriteAllTextAsync(Cursor(e.Ruta), Id(2).ToString());
        DatosDeComprobante[] datos = { Datos(4), Datos(0), Datos(3), Datos(1) };
        ComprobantesEnDisco disco = new(e.Ruta);
        List<Guid> vistos = new();
        await new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, async (d, t) =>
        {
            vistos.Add(d.IdReserva);
            await disco.GenerarAsync(d, t);
        }, CancellationToken.None);
        Exigir(vistos.SequenceEqual(new[] { Id(3), Id(4), Id(0), Id(1) }), "Incluye inserciones a ambos lados del cursor y fechas empatadas");
        File.Delete(disco.RutaDe(Datos(0)));
        await disco.RecuperarAsync(datos.Reverse().ToArray());
        Exigir(File.Exists(disco.RutaDe(Datos(0))), "Una nueva vuelta vuelve a recuperar comprobantes anteriores");
    }

    private static async Task CursorCorrupto()
    {
        using CarpetaRecuperacion e = new();
        ComprobantesEnDisco disco = new(e.Ruta);
        foreach (string corrupto in new[] { "incompleto", new string('x', 4096) })
        {
            await File.WriteAllTextAsync(Cursor(e.Ruta), corrupto);
            await File.WriteAllTextAsync(Cursor(e.Ruta) + ".tmp", Id(999).ToString());
            await disco.RecuperarAsync(new[] { Datos(1) });
            Exigir(await File.ReadAllTextAsync(Cursor(e.Ruta)) == Id(1).ToString() && !File.Exists(Cursor(e.Ruta) + ".tmp")
                && File.Exists(disco.RutaDe(Datos(1))), "El cursor se repara sin usar un temporal no publicado");
        }
    }

    private static async Task PublicacionDelCursorFallida()
    {
        using CarpetaRecuperacion e = new();
        ComprobantesEnDisco disco = new(e.Ruta);
        DatosDeComprobante[] datos = { Datos(1), Datos(2) };
        Exception error = await Pruebas.Excepcion<Exception>(() => new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, async (d, t) =>
        {
            await disco.GenerarAsync(d, t);
            Directory.CreateDirectory(Cursor(e.Ruta));
        }, CancellationToken.None));
        Exigir(error is IOException or UnauthorizedAccessException, "El destino ocupado debe producir un error de almacenamiento");
        string hash = Hash(disco.RutaDe(Datos(1)));
        Exigir(!File.Exists(disco.RutaDe(Datos(2))) && !File.Exists(Cursor(e.Ruta) + ".tmp"), "Un fallo general de estado detiene el recorrido y limpia el temporal");
        Directory.Delete(Cursor(e.Ruta));
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(datos);
        Exigir(Hash(disco.RutaDe(Datos(1))) == hash && File.Exists(disco.RutaDe(Datos(2))), "Reintentar no pierde lo publicado antes del fallo");
    }

    private static async Task LecturaDelCursorFallida()
    {
        using CarpetaRecuperacion e = new();
        await File.WriteAllTextAsync(Cursor(e.Ruta), Id(1).ToString());
        int llamados = 0;
        using (FileStream bloqueo = new(Cursor(e.Ruta), FileMode.Open, FileAccess.Read, FileShare.None))
            await Pruebas.Excepcion<IOException>(() => new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(new[] { Datos(2) },
                (_, _) => { llamados++; return Task.CompletedTask; }, CancellationToken.None));
        Exigir(llamados == 0 && await File.ReadAllTextAsync(Cursor(e.Ruta)) == Id(1).ToString(), "Un error de lectura no reinicia el cursor silenciosamente");
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(new[] { Datos(2) });
    }

    private static async Task EscrituraDelCursorFallida()
    {
        using CarpetaRecuperacion e = new();
        await File.WriteAllTextAsync(Cursor(e.Ruta), Id(1).ToString());
        await File.WriteAllTextAsync(Cursor(e.Ruta) + ".tmp", "escritura interrumpida");
        using (FileStream bloqueo = new(Cursor(e.Ruta) + ".tmp", FileMode.Open, FileAccess.Read, FileShare.None))
            await Pruebas.Excepcion<IOException>(() => new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(new[] { Datos(2) },
                (_, _) => Task.CompletedTask, CancellationToken.None));
        Exigir(await File.ReadAllTextAsync(Cursor(e.Ruta)) == Id(1).ToString(), "No se publica un cursor parcial ni se pierde la posición previa");
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(new[] { Datos(2) });
        Exigir(!File.Exists(Cursor(e.Ruta) + ".tmp"), "El siguiente guardado recupera el temporal anterior");
    }

    private static async Task ErroresIndividuales()
    {
        using CarpetaRecuperacion e = new();
        ComprobantesEnDisco disco = new(e.Ruta);
        DatosDeComprobante[] datos = Enumerable.Range(1, 4).Select(Datos).ToArray();
        await disco.GenerarAsync(datos[0]);
        await File.WriteAllTextAsync(disco.RutaDe(datos[0]), "contenido alterado para revisión");
        string hash = Hash(disco.RutaDe(datos[0]));
        TextWriter anterior = Console.Error;
        using StringWriter errores = new();
        try
        {
            Console.SetError(errores);
            await new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(datos, (d, t) =>
            {
                if (d.IdReserva == Id(2)) throw new IOException("Error de lectura simulado");
                if (d.IdReserva == Id(3)) throw new UnauthorizedAccessException("Permiso denegado simulado");
                return disco.GenerarAsync(d, t);
            }, CancellationToken.None);
        }
        finally { Console.SetError(anterior); }
        Exigir(Hash(disco.RutaDe(datos[0])) == hash && File.Exists(disco.RutaDe(datos[3])) && errores.ToString().Contains("se conserva")
            && errores.ToString().Contains("Error de lectura") && errores.ToString().Contains("Permiso denegado"), "Cada fallo debe informarse sin impedir los posteriores");
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(datos);
        Exigir(datos.All(d => File.Exists(disco.RutaDe(d))) && Hash(disco.RutaDe(datos[0])) == hash, "Al volver el almacenamiento se reintentan los fallidos");
    }

    private static async Task Cancelacion()
    {
        using CarpetaRecuperacion e = new();
        using CancellationTokenSource token = new();
        token.Cancel();
        await Pruebas.Excepcion<OperationCanceledException>(() => new ComprobantesEnDisco(e.Ruta).RecuperarAsync(new[] { Datos(1) }, token.Token));
        Exigir(!Directory.EnumerateFileSystemEntries(e.Ruta).Any(), "Cancelar antes de comenzar no modifica archivos");
        using CancellationTokenSource cierre = new();
        bool finalizado = false;
        await Pruebas.Excepcion<OperationCanceledException>(() => new RecuperacionDeComprobantes(e.Ruta).EjecutarAsync(new[] { Datos(1) }, async (_, t) =>
        {
            try { cierre.Cancel(); await Task.Delay(Timeout.Infinite, t); }
            finally { finalizado = true; }
        }, cierre.Token));
        Exigir(finalizado && !File.Exists(Cursor(e.Ruta) + ".tmp"), "Se observa el final de la tarea y el guardado antes de devolver cancelación");
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(new[] { Datos(1) });
    }

    private static async Task Concurrencia()
    {
        await using EscenarioDeComprobantes e = new(stock: 3);
        Reserva primera = await e.Aprobar();
        File.Delete(e.Ruta(primera));
        Task[] recuperaciones = Enumerable.Range(0, 8).Select(_ => e.Servicio.RecuperarComprobantesAsync()).ToArray();
        Task<Reserva> aprobacion = e.Aprobar();
        await Task.WhenAll(recuperaciones.Append(e.Servicio.CancelarReservaAsync(primera.Id, e.Usuario)).Append(aprobacion));
        Reserva segunda = await aprobacion;
        Exigir(e.Reservas.Compras == 2 && (await e.Reservas.BuscarAsync(primera.Id))!.Estado == EstadoDeReserva.Cancelada
            && segunda.Estado == EstadoDeReserva.Confirmada && segunda.NumeroComprobante == 2, "Solo una compra y un número por aprobación");
        Exigir(File.Exists(e.Ruta(primera)) && File.Exists(e.Ruta(segunda))
            && !Directory.EnumerateFiles(e.Directorio, "*.tmp", SearchOption.AllDirectories).Any(), "La recuperación no interfiere con publicación ni cancelación");
    }

    private static async Task CancelacionConFalloDeCursor()
    {
        await using EscenarioDeComprobantes e = new();
        await e.Aprobar();
        using CancellationTokenSource cierre = new();
        e.Generador.Accion = (_, t) =>
        {
            Directory.CreateDirectory(Cursor(e.Directorio));
            cierre.Cancel();
            return Task.FromCanceled(t);
        };
        TextWriter anterior = Console.Error;
        using StringWriter errores = new();
        try
        {
            Console.SetError(errores);
            await Pruebas.Excepcion<OperationCanceledException>(() => e.Servicio.RecuperarComprobantesAsync(cierre.Token));
        }
        finally { Console.SetError(anterior); }
        Exigir(errores.ToString().Contains("No se pudieron recuperar") && !errores.ToString().Contains("agotó su tiempo"),
            "El error de estado se informa sin ocultar la cancelación externa ni confundirla con el presupuesto");
    }

    private static async Task CicloVacioYLimpieza()
    {
        using CarpetaRecuperacion e = new();
        MarcaDeEjecucion marca = new(e.Ruta);
        marca.Poner();
        ComprobantesEnDisco disco = new(e.Ruta);
        await disco.RecuperarAsync(new[] { Datos(2) });
        await new ComprobantesEnDisco(e.Ruta).RecuperarAsync(Array.Empty<DatosDeComprobante>());
        Exigir(await File.ReadAllTextAsync(Cursor(e.Ruta)) == "" && marca.QuedoDeUnCierreInseguro(), "Una base vacía reinicia el cursor y conserva la marca");
        await disco.RecuperarAsync(new[] { Datos(1) });
        await File.WriteAllTextAsync(Cursor(e.Ruta) + ".tmp", "incompleto");
        Exigir(disco.BorrarTodos() == 0 && marca.QuedoDeUnCierreInseguro()
            && Directory.EnumerateFileSystemEntries(e.Ruta).Single() == Path.Combine(e.Ruta, MarcaDeEjecucion.NombreDeArchivo),
            "La política de limpieza elimina cursor y temporal pero preserva la marca hasta completar el ciclo");
        await disco.RecuperarAsync(Array.Empty<DatosDeComprobante>());
        marca.Quitar();
        Exigir(!marca.QuedoDeUnCierreInseguro(), "El cierre completo sigue retirando la marca");
    }

    private static async Task UltimaUnidad()
    {
        foreach (int clientes in new[] { 2, 5, 20 })
        for (int ronda = 0; ronda < 3; ronda++)
        {
            await using EscenarioDeComprobantes e = new(stock: 1, plazo: TimeSpan.FromMilliseconds(30));
            Guid[] ids = await Task.WhenAll(Enumerable.Range(0, clientes).Select(_ => e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario)));
            await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2));
            Reserva[] filas = await Task.WhenAll(ids.Select(async id => (await e.Reservas.BuscarAsync(id))!));
            await e.Servicio.RecuperarComprobantesAsync();
            Exigir(filas.Count(r => r.Estado == EstadoDeReserva.Confirmada) == 1
                && filas.Count(r => r.Estado == EstadoDeReserva.Rechazada) == clientes - 1 && e.Reservas.Compras == 1,
                $"Stock uno con {clientes} clientes, ronda {ronda + 1}: exactamente una compra");
        }
    }

    private static async Task ReintentoDeResolucion()
    {
        await using EscenarioDeComprobantes e = new(plazo: TimeSpan.FromMilliseconds(20));
        e.Reservas.FallarPrimeraBusqueda = true;
        Guid id = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        Exigir(await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(13)), "El reintento debe terminar después de la pausa del resolutor");
        Reserva reserva = (await e.Reservas.BuscarAsync(id))!;
        await e.Servicio.RecuperarComprobantesAsync();
        Exigir(reserva.Estado == EstadoDeReserva.Confirmada && reserva.NumeroComprobante == 1 && e.Reservas.Compras == 1
            && File.Exists(e.Ruta(reserva)), "La resolución recuperada produce una sola aprobación, Compra y numeración");
    }
}
