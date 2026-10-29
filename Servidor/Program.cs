using System.Net.Sockets;
using System.Runtime.InteropServices;
using Common;
using MySqlConnector;
using Servidor.Dominio.Repositorios;
using Servidor.Dominio.Servicios;
using Servidor.Persistencia;

namespace Servidor;

internal static class Program
{
    private const string OrdenDeSalida = "salir";
    private const int IntentosDeConexionConLaBase = 15;
    private static readonly TimeSpan DemoraEntreIntentos = TimeSpan.FromSeconds(2);
    // Corto a propósito: el cierre de las conexiones va antes y todo tiene que entrar en los 20 s de
    // gracia que fijan Compose y la guía (un docker stop sin -t solo da 10 s antes del SIGKILL).
    private static readonly TimeSpan EsperaMaximaDeResoluciones = TimeSpan.FromSeconds(3);

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            await EjecutarAsync();
            return 0;
        }
        catch (ConfiguracionInvalidaException exception)
        {
            Console.Error.WriteLine($"Configuración inválida: {exception.Message}");
            return 1;
        }
        catch (SocketException exception)
        {
            Console.Error.WriteLine($"No se pudo iniciar el servidor: {exception.Message}");
            return 1;
        }
        catch (MySqlException exception)
        {
            Console.Error.WriteLine($"No se pudo conectar con la base de datos: {exception.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            // Se pidió el cierre (Ctrl+C, docker stop) mientras todavía se esperaba a MySQL.
            Console.WriteLine("Servidor detenido antes de terminar de arrancar.");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                $"Error de entrada/salida del servidor: {exception.Message}");
            return 1;
        }
    }

    private static async Task EjecutarAsync()
    {
        ConfiguracionServidor configuracion = ConfiguracionServidor.Cargar();
        using CancellationTokenSource cierre = new();
        using IDisposable señales = RegistrarSeñalesDeCierre(cierre);

        FabricaDeConexionesMysql conexiones = new(configuracion.MysqlConnectionString);
        await conexiones.EsperarDisponibilidadAsync(
            IntentosDeConexionConLaBase, DemoraEntreIntentos, cierre.Token);

        // Wiring: el dominio recibe los puertos y acá se decide que los implementa MySQL.
        IRepositorioDeUsuarios repositorioDeUsuarios = new MysqlRepositorioDeUsuarios(conexiones);
        IRepositorioDeModelos repositorioDeModelos = new MysqlRepositorioDeModelos(conexiones);
        IRepositorioDeReservas repositorioDeReservas = new MysqlRepositorioDeReservas(conexiones);
        IRepositorioDeActividades repositorioDeActividades = new MysqlRepositorioDeActividades(conexiones);
        CandadoGlobal candado = new();
        // Se cancela al cerrar y corta las esperas de las reservas pendientes sin tocarlas.
        using CancellationTokenSource apagado = new();
        ServicioDeUsuarios usuarios = new(repositorioDeUsuarios, repositorioDeActividades, candado);
        // Las imágenes pertenecen a modelos guardados en la base: un cierre seguro no las toca. Solo
        // se descartan, junto con todo lo demás, al arrancar después de un cierre inseguro.
        ImagenesEnDisco imagenes = new(configuracion.ImagesDirectory);
        ServicioDeModelos modelos = new(repositorioDeModelos, repositorioDeReservas, candado, imagenes);
        ComprobantesEnDisco comprobantes = new(configuracion.ReceiptsDirectory);
        ServicioDeReservas reservas = new(
            repositorioDeReservas,
            repositorioDeModelos,
            candado,
            comprobantes,
            configuracion.ReservationTimeout,
            apagado.Token);
        EjecutorDeComandos ejecutor = new(usuarios, modelos, reservas, imagenes, comprobantes);

        MarcaDeEjecucion marca = new(configuracion.ReceiptsDirectory);
        await using ServidorTcp servidor = new(configuracion, ejecutor);
        try
        {
            // Antes de aceptar clientes: si el proceso anterior murió sin cerrar se resuelve ese
            // cierre inseguro; después la carpeta de imágenes se ajusta a la base y las reservas que
            // quedaron pendientes se reprograman.
            await ResolverCierreInseguroAsync(
                marca, configuracion, new MysqlLimpiezaDeDatos(conexiones), imagenes, comprobantes);
            marca.Poner();
            await modelos.ReconciliarImagenesAsync();
            await reservas.RecuperarComprobantesAsync(cierre.Token);
            await reservas.ReprogramarPendientesAsync();
            servidor.Iniciar();
            await EsperarCierreAsync(cierre.Token);
        }
        finally
        {
            await apagado.CancelAsync();
            await servidor.DetenerAsync();
            // Con los clientes ya cerrados no entran reservas nuevas: solo quedan las que se resolvían.
            await reservas.EsperarResolucionesEnCursoAsync(EsperaMaximaDeResoluciones);
            // Recién con todo cerrado el cierre cuenta como seguro y la marca se retira. La orden de
            // consola, Ctrl+C y docker stop llegan acá; cerrar la ventana o matar el proceso, no.
            marca.Quitar();
        }
    }

    // Un cierre inseguro no deja ejecutar nada en el momento, así que se detecta y se resuelve al
    // arrancar: con la base ya vacía, ningún archivo de imágenes o comprobantes tiene dueño. Si la
    // base falla, la excepción llega a Main, la marca queda y el próximo arranque lo reintenta.
    private static async Task ResolverCierreInseguroAsync(
        MarcaDeEjecucion marca,
        ConfiguracionServidor configuracion,
        MysqlLimpiezaDeDatos limpieza,
        ImagenesEnDisco imagenes,
        ComprobantesEnDisco comprobantes)
    {
        if (!marca.QuedoDeUnCierreInseguro())
        {
            return;
        }

        if (!configuracion.BorrarDatosTrasCierreInseguro)
        {
            Console.WriteLine(
                "El cierre anterior fue inseguro. Los datos se conservan porque " +
                "BORRAR_DATOS_TRAS_CIERRE_INSEGURO está desactivado.");
            return;
        }

        Console.WriteLine(
            "El cierre anterior fue inseguro: se descartan usuarios, modelos, reservas, historial, " +
            "imágenes y comprobantes.");
        int filas = await limpieza.BorrarTodoAsync();
        int sinBorrar = imagenes.BorrarTodas() + comprobantes.BorrarTodos();
        Console.WriteLine($"Se eliminaron {filas} fila(s) de la base de datos.");
        if (sinBorrar > 0)
        {
            Console.Error.WriteLine(
                $"{sinBorrar} archivo(s) o carpeta(s) no se pudieron borrar; revise los permisos de las carpetas de datos.");
        }
    }

    // docker stop manda SIGTERM; Ctrl+C manda SIGINT. Los dos disparan el mismo cierre ordenado.
    private static IDisposable RegistrarSeñalesDeCierre(CancellationTokenSource cierre)
    {
        PosixSignalRegistration sigterm = PosixSignalRegistration.Create(
            PosixSignal.SIGTERM, contexto => PedirCierre(contexto, cierre));
        PosixSignalRegistration sigint = PosixSignalRegistration.Create(
            PosixSignal.SIGINT, contexto => PedirCierre(contexto, cierre));
        return new RegistroDeSeñales(sigterm, sigint);
    }

    private static void PedirCierre(PosixSignalContext contexto, CancellationTokenSource cierre)
    {
        // Cancel en true evita que el proceso muera de golpe: el cierre lo hace Main.
        contexto.Cancel = true;
        cierre.Cancel();
    }

    private static async Task EsperarCierreAsync(CancellationToken cierre)
    {
        try
        {
            // Sin consola interactiva (docker run sin -i) ReadLine devolvería null enseguida y el
            // servidor se cerraría al arrancar: ahí solo se espera la señal.
            if (Console.IsInputRedirected)
            {
                await Task.Delay(Timeout.Infinite, cierre);
                return;
            }

            // Console.ReadLine no tiene versión async ni cancelable, así que se lo aísla en un
            // Task.Run (única razón de ser de ese Task.Run) y se espera la orden o la señal.
            Task ordenDeSalida = Task.Run(LeerOrdenesDeConsola);
            Task terminada = await Task.WhenAny(ordenDeSalida, Task.Delay(Timeout.Infinite, cierre));
            await terminada;
        }
        catch (OperationCanceledException)
        {
            // Llegó una señal de cierre. Es la salida normal desde Docker.
        }
    }

    private static void LeerOrdenesDeConsola()
    {
        Console.WriteLine($"Escriba '{OrdenDeSalida}' para cerrar el servidor.");
        bool esperandoOrden = true;
        while (esperandoOrden)
        {
            string? orden = Console.ReadLine();
            // Fin de entrada cierra igual que la orden.
            esperandoOrden = orden is not null && !EsOrdenDeSalida(orden);
            if (esperandoOrden)
                Console.WriteLine($"Orden desconocida. Escriba '{OrdenDeSalida}'.");
        }
    }

    private static bool EsOrdenDeSalida(string orden)
        => orden.Equals(OrdenDeSalida, StringComparison.OrdinalIgnoreCase);

    private sealed class RegistroDeSeñales : IDisposable
    {
        private readonly IDisposable[] _registros;

        public RegistroDeSeñales(params IDisposable[] registros)
        {
            _registros = registros;
        }

        public void Dispose()
        {
            foreach (IDisposable registro in _registros)
            {
                registro.Dispose();
            }
        }
    }
}
