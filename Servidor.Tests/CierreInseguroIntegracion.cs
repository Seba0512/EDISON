using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Common;

// Cliente de prueba con el protocolo real. Requiere un servidor de pruebas aislado.
internal static class CierreInseguroIntegracion
{
    private const string Autor = "cierresautor";
    private const string Clave = "clave_cierres_pruebas";
    private const string Modelo = "cierresmodelo";
    private static readonly byte[] Imagen = Enumerable.Range(0, 65537).Select(i => (byte)(i % 251)).ToArray();

    public static async Task<int> Ejecutar(string[] args)
    {
        if (Environment.GetEnvironmentVariable("H04_AISLADO") != "SI")
            throw new Exception("Esta prueba requiere un servidor aislado y H04_AISLADO=SI");
        int puerto = int.Parse(args[1]);
        if (args[0] == "--recuperacion-listo")
        {
            await EsperarServidor(puerto);
            return 0;
        }
        if (args[0] == "--recuperacion-cliente-real")
        {
            await ClienteDeConsola(puerto, args[2]);
            return 0;
        }
        if (args[0] == "--recuperacion-clientes")
        {
            await ClientesDuranteCierre(puerto, args[2]);
            return 0;
        }
        await using ClienteRecuperacion cliente = await ClienteRecuperacion.Conectar(puerto);
        switch (args[0])
        {
            case "--recuperacion-crear":
                await cliente.Pedir(Comandos.Registrar, Mensajes.Unir(Autor, Clave));
                await cliente.Login();
                string datos = Mensajes.Unir(Modelo, "prueba de recuperación", "100", FormatoDeCampos.DeFecha(DateTime.Today.AddDays(10)), "4");
                await cliente.Pedir(Comandos.AltaDeModelo, datos);
                await cliente.Pedir(Comandos.ModificarModelo, datos.Replace("#100#", "#125#"));
                await cliente.Subir(Modelo, Imagen);
                // Otra imagen se elimina con su modelo según SR3, sin tocar la imagen que se conserva.
                await cliente.Pedir(Comandos.AltaDeModelo, datos.Replace(Modelo, "cierresbaja"));
                await cliente.Subir("cierresbaja", Imagen);
                await cliente.Pedir(Comandos.BajaDeModelo, "cierresbaja");
                Guid cancelada = await cliente.Reservar();
                await cliente.Pedir(Comandos.CancelarReserva, cancelada.ToString());
                await cliente.Reservar();
                await Verificar(cliente);
                await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
                {
                    await using ClienteRecuperacion otro = await ClienteRecuperacion.Conectar(puerto);
                    await otro.Login();
                    await otro.Pedir(Comandos.ConsultarModelo, Modelo);
                }));
                Console.WriteLine("PASS | Regresión funcional TCP real: registro, ABM, imagen por bloques, reservas, cancelación, Compra y 5 clientes");
                break;
            case "--recuperacion-verificar":
                await cliente.Login();
                await Verificar(cliente);
                break;
            case "--recuperacion-reservar":
                await cliente.Login();
                await cliente.Reservar();
                break;
            default: throw new Exception("Modo de recuperación desconocido");
        }
        return 0;
    }

    private static async Task Verificar(ClienteRecuperacion cliente)
    {
        IReadOnlyList<ReservaListada> reservas = Array.Empty<ReservaListada>();
        Stopwatch reloj = Stopwatch.StartNew();
        while (reloj.Elapsed < TimeSpan.FromSeconds(10))
        {
            reservas = Mensajes.AReservasListadas(await cliente.Pedir(Comandos.ConsultarMisReservas, ""));
            if (reservas.Any(r => r.Estado == "Confirmada")) break;
            await Task.Delay(50);
        }
        Pruebas.Exigir(reservas.Count(r => r.Estado == "Confirmada") == 1
            && reservas.Count(r => r.Estado == "Cancelada") == 1, "Deben persistir aprobación y cancelación");
        DetalleDeModelo detalle = Mensajes.ADetalleDeModelo(await cliente.Pedir(Comandos.ConsultarModelo, Modelo));
        Pruebas.Exigir(detalle.Precio == 125 && detalle.UnidadesDisponibles == 3, "La modificación y el stock deben conservarse");
        byte[] imagen = await cliente.Descargar(Comandos.DescargarImagen, Modelo);
        Pruebas.Exigir(imagen.SequenceEqual(Imagen), "La imagen TCP debe conservar sus 65537 bytes");
        byte[] recibo = await cliente.Descargar(Comandos.DescargarComprobante, reservas.Single(r => r.Estado == "Confirmada").Id.ToString());
        Pruebas.Exigir(Encoding.UTF8.GetString(recibo).Contains("Precio: 125.00"), "El TXT debe usar el precio aprobado");
        var actividades = Mensajes.AActividades(await cliente.Pedir(Comandos.ConsultarHistorial, ""));
        Pruebas.Exigir(actividades.Count(a => a.Tipo == "Compra") == 1, "Reiniciar o recuperar TXT no debe duplicar compras");
        Console.WriteLine("PASS | Recuperación SQL/TCP: stock, cancelación, imagen, TXT y una sola Compra");
    }

    private static async Task ClientesDuranteCierre(int puerto, string listo)
    {
        List<ClienteRecuperacion> clientes = new();
        try
        {
            for (int i = 0; i < 5; i++)
            {
                ClienteRecuperacion cliente = await ClienteRecuperacion.Conectar(puerto);
                clientes.Add(cliente);
                await cliente.Login();
            }
            await File.WriteAllTextAsync(listo, "5 clientes reales conectados");
            await Task.WhenAll(clientes.Select(c => c.ExigirFinDeConexion()));
            Console.WriteLine("PASS | Cierre ordenado los 5 clientes recibieron EOF durante el cierre");
        }
        finally { foreach (ClienteRecuperacion cliente in clientes) await cliente.DisposeAsync(); }
    }

    private static async Task ClienteDeConsola(int puerto, string ejecutable)
    {
        ProcessStartInfo inicio = new("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        inicio.ArgumentList.Add(Path.GetFullPath(ejecutable));
        inicio.Environment["SERVIDOR_HOST"] = "127.0.0.1";
        inicio.Environment["SERVIDOR_PUERTO"] = puerto.ToString();
        using Process proceso = Process.Start(inicio) ?? throw new Exception("No se pudo iniciar el cliente real");
        Task<string> salida = proceso.StandardOutput.ReadToEndAsync();
        Task<string> errores = proceso.StandardError.ReadToEndAsync();
        try
        {
            // Login, historial, logout, salida; los Enter respetan las pausas del menú real.
            await proceso.StandardInput.WriteAsync($"2\n{Autor}\n{Clave}\n10\n\n11\n\n3\n");
            proceso.StandardInput.Close();
            await proceso.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string texto = await salida;
            Pruebas.Exigir(proceso.ExitCode == 0 && texto.Contains(Autor) && texto.Contains("Compra"),
                "El cliente real debe consultar el historial y cerrar sesión: " + texto + await errores);
            Console.WriteLine("PASS | Regresión funcional Cliente.dll real: login, historial con Compra, logout y salida");
        }
        finally
        {
            if (!proceso.HasExited) { proceso.Kill(entireProcessTree: true); await proceso.WaitForExitAsync(); }
            await salida;
            await errores;
        }
    }

    private static async Task EsperarServidor(int puerto)
    {
        // El proxy de Docker puede aceptar TCP antes de que la aplicación termine de arrancar.
        // Esperar una respuesta del protocolo evita declarar listo ese intervalo transitorio.
        Stopwatch reloj = Stopwatch.StartNew();
        Exception? ultimo = null;
        while (reloj.Elapsed < TimeSpan.FromSeconds(10))
        {
            try
            {
                await using ClienteRecuperacion cliente = await ClienteRecuperacion.Conectar(puerto, TimeSpan.FromSeconds(1));
                await cliente.Pedir(99, "", exigirOk: false);
                return;
            }
            catch (Exception error) when (error is IOException or SocketException or ConexionCerradaException or OperationCanceledException)
            {
                ultimo = error;
                await Task.Delay(50);
            }
        }
        throw new TimeoutException("El servidor no respondió al protocolo durante el arranque", ultimo);
    }

    private sealed class ClienteRecuperacion : IAsyncDisposable
    {
        private readonly TcpClient _cliente = new();
        private readonly CancellationTokenSource _limite;
        private readonly CodecDeTramas _codec = new();
        private NetworkStream Red => _cliente.GetStream();
        private ClienteRecuperacion(TimeSpan limite) => _limite = new(limite);
        public static async Task<ClienteRecuperacion> Conectar(int puerto, TimeSpan? limite = null)
        {
            ClienteRecuperacion cliente = new(limite ?? TimeSpan.FromSeconds(35));
            try { await cliente._cliente.ConnectAsync("127.0.0.1", puerto, cliente._limite.Token); return cliente; }
            catch { await cliente.DisposeAsync(); throw; }
        }
        public Task<string> Login() => Pedir(Comandos.IniciarSesion, Mensajes.Unir(Autor, Clave));
        public async Task<string> Pedir(int comando, string texto, bool exigirOk = true)
        {
            await _codec.EscribirAsync(Red, new Trama(comando, TextoUtf8.Codificar(texto)), _limite.Token);
            return await Respuesta(exigirOk);
        }
        private async Task<string> Respuesta(bool exigirOk = true)
        {
            await using RespuestaDelServidor respuesta = RespuestaDelServidor.Decodificar(await _codec.LeerAsync(Red, _limite.Token));
            string texto = respuesta.ContenidoComoTexto();
            Pruebas.Exigir(!exigirOk || respuesta.Estado == Estados.Ok, texto);
            return texto;
        }
        public async Task<Guid> Reservar()
        {
            string respuesta = await Pedir(Comandos.SolicitarReserva, Modelo);
            return Guid.Parse(respuesta.Split(' ')[1]);
        }
        public async Task Subir(string modelo, byte[] bytes)
        {
            await Pedir(Comandos.SubirImagen, Mensajes.DeSubidaDeImagen(new(modelo, "prueba.jpg", bytes.Length)));
            await using MemoryStream archivo = new(bytes);
            await new TransferenciaPorPartes(Red).EnviarAsync(archivo, bytes.Length, _limite.Token);
            await Respuesta();
        }
        public async Task<byte[]> Descargar(int comando, string texto)
        {
            ArchivoAnunciado anuncio = Mensajes.AArchivoAnunciado(await Pedir(comando, texto));
            await using MemoryStream destino = new();
            await new TransferenciaPorPartes(Red).RecibirAsync(destino, anuncio.Largo, _limite.Token);
            return destino.ToArray();
        }
        public async Task ExigirFinDeConexion()
        {
            byte[] byteDePrueba = new byte[1];
            Pruebas.Exigir(await Red.ReadAsync(byteDePrueba, _limite.Token) == 0, "El servidor debe cerrar las conexiones activas");
        }
        public ValueTask DisposeAsync() { _cliente.Dispose(); _limite.Dispose(); return ValueTask.CompletedTask; }
    }
}
