using Servidor;

internal static class CierreInseguroTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("Cierre inseguro: la limpieza de comprobantes conserva la marca y elimina recibos y temporales", MarcaProtegida);
        yield return new("Cierre inseguro: un comprobante bloqueado no impide conservar la marca ni el reintento", ReciboBloqueado, true);
        yield return new("Cierre inseguro: marca no eliminable se informa y puede retirarse tras liberar el archivo", MarcaBloqueada, true);
        yield return new("Cierre inseguro: no se anuncia drenaje completo mientras queda una resolución en curso", DrenajeIncompleto);
        yield return new("Cierre inseguro: un cierre sin resoluciones pendientes informa drenaje completo", DrenajeCompleto);
    }

    private static Task MarcaProtegida()
    {
        using CarpetaRecuperacion e = new();
        MarcaDeEjecucion marca = new(e.Ruta);
        marca.Poner();
        string archivo = Path.Combine(e.Ruta, MarcaDeEjecucion.NombreDeArchivo);
        byte[] antes = File.ReadAllBytes(archivo);
        Directory.CreateDirectory(Path.Combine(e.Ruta, "comprador"));
        File.WriteAllText(Path.Combine(e.Ruta, "comprador", "recibo.txt"), "comprobante sintético");
        File.WriteAllText(Path.Combine(e.Ruta, "recibo.tmp"), "temporal sintético");
        ComprobantesEnDisco disco = new(e.Ruta);
        Pruebas.Exigir(disco.BorrarTodos() == 0 && disco.BorrarTodos() == 0, "La limpieza debe ser repetible");
        Pruebas.Exigir(marca.QuedoDeUnCierreInseguro() && File.ReadAllBytes(archivo).SequenceEqual(antes)
            && Directory.EnumerateFileSystemEntries(e.Ruta).Single() == archivo,
            "La marca anterior debe sobrevivir íntegra, incluso antes de crear la nueva");
        marca.Quitar();
        Pruebas.Exigir(!marca.QuedoDeUnCierreInseguro(), "El cierre seguro debe poder retirar la marca protegida");
        return Task.CompletedTask;
    }

    private static Task ReciboBloqueado()
    {
        using CarpetaRecuperacion e = new();
        MarcaDeEjecucion marca = new(e.Ruta);
        marca.Poner();
        string recibo = Path.Combine(e.Ruta, "recibo.txt");
        File.WriteAllText(recibo, "no se pudo borrar todavía");
        ComprobantesEnDisco disco = new(e.Ruta);
        using (FileStream bloqueo = new(recibo, FileMode.Open, FileAccess.Read, FileShare.None))
            Pruebas.Exigir(disco.BorrarTodos() == 1 && marca.QuedoDeUnCierreInseguro(),
                "La falla física debe conservar tanto el recibo como la señal de recuperación");
        Pruebas.Exigir(disco.BorrarTodos() == 0 && !File.Exists(recibo) && marca.QuedoDeUnCierreInseguro(),
            "Liberar el archivo debe permitir reintentar sin reconstruir manualmente la marca");
        return Task.CompletedTask;
    }

    private static async Task DrenajeIncompleto()
    {
        await using EscenarioDeComprobantes e = new();
        TaskCompletionSource entro = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource seguir = new(TaskCreationOptions.RunContinuationsAsynchronously);
        e.Generador.Accion = async (_, _) => { entro.TrySetResult(); await seguir.Task; };
        try
        {
            await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
            await entro.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Pruebas.Exigir(!await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromMilliseconds(20)),
                "Un timeout no equivale a finalizar la resolución");
        }
        finally { seguir.TrySetResult(); }
        Pruebas.Exigir(await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(2)),
            "El segundo drenaje debe observar la resolución terminada");
    }

    private static Task MarcaBloqueada()
    {
        using CarpetaRecuperacion e = new();
        MarcaDeEjecucion marca = new(e.Ruta);
        marca.Poner();
        TextWriter anterior = Console.Error;
        using StringWriter errores = new();
        try
        {
            Console.SetError(errores);
            using FileStream bloqueo = new(Path.Combine(e.Ruta, MarcaDeEjecucion.NombreDeArchivo),
                FileMode.Open, FileAccess.Read, FileShare.None);
            marca.Quitar();
            Pruebas.Exigir(marca.QuedoDeUnCierreInseguro() && errores.ToString().Contains("No se pudo quitar"),
                "La falla al retirar la marca debe quedar visible y conservar la señal");
        }
        finally { Console.SetError(anterior); }
        marca.Quitar();
        Pruebas.Exigir(!marca.QuedoDeUnCierreInseguro(), "La marca debe retirarse al poder completar el cierre");
        return Task.CompletedTask;
    }

    private static async Task DrenajeCompleto()
    {
        await using EscenarioDeComprobantes e = new();
        Pruebas.Exigir(await e.Servicio.EsperarResolucionesEnCursoAsync(TimeSpan.FromSeconds(1)),
            "No debe quedar un falso cierre incompleto cuando no hay trabajo en curso");
    }
}

internal sealed class CarpetaRecuperacion : IDisposable
{
    private static readonly string Raiz = Path.GetFullPath(Path.Combine("datos", "recuperacion-tests"));
    public string Ruta { get; } = Path.Combine(Raiz, Guid.NewGuid().ToString("N"));
    public CarpetaRecuperacion() => Directory.CreateDirectory(Ruta);
    public void Dispose()
    {
        if (!Ruta.StartsWith(Raiz + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new Exception("Carpeta de recuperación fuera de su raíz de pruebas");
        Directory.Delete(Ruta, recursive: true);
    }
}
