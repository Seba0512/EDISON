using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ServidorDeComprobantes.Tests;

internal sealed record PedidoRecibido(string Metodo, string Ruta, string Cuerpo);

internal sealed record RespuestaDePrueba(int Estado, TimeSpan Demora = default, string? Ubicacion = null);

// Endpoint HTTP local de prueba, sin internet ni permisos de administrador: escucha en un puerto
// libre de loopback, registra cada pedido y responde lo que indique la prueba (un estado, una
// demora para provocar el timeout o una redirección).
internal sealed class ServidorHttpDePrueba : IAsyncDisposable
{
    private const string FinDeEncabezados = "\r\n\r\n";
    private const string EncabezadoDeLargo = "content-length:";

    private readonly TcpListener _escucha = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _fin = new();
    private readonly Task _bucle;

    public ServidorHttpDePrueba()
    {
        _escucha.Start();
        _bucle = AceptarAsync();
    }

    public ConcurrentQueue<PedidoRecibido> Pedidos { get; } = new();

    public Func<PedidoRecibido, RespuestaDePrueba> Responder { get; set; } = _ => new RespuestaDePrueba(204);

    public int Puerto => ((IPEndPoint)_escucha.LocalEndpoint).Port;

    // IPv4 literal y no "localhost": en Windows, localhost prueba primero ::1 y una conexión
    // rechazada ahí demora unos 2 s, más que el timeout corto de las pruebas.
    public Uri Url(string ruta) => new($"http://127.0.0.1:{Puerto}{ruta}");

    public async ValueTask DisposeAsync()
    {
        _fin.Cancel();
        _escucha.Stop();
        await _bucle;
        _fin.Dispose();
    }

    private async Task AceptarAsync()
    {
        while (!_fin.IsCancellationRequested)
        {
            try
            {
                TcpClient cliente = await _escucha.AcceptTcpClientAsync(_fin.Token);
                _ = AtenderAsync(cliente);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException
                                              or ObjectDisposedException)
            {
                return;
            }
        }
    }

    // El cliente puede cortar antes de la respuesta (timeout): eso es parte de la prueba, no un error.
    private async Task AtenderAsync(TcpClient cliente)
    {
        using (cliente)
        {
            try
            {
                NetworkStream red = cliente.GetStream();
                PedidoRecibido pedido = await LeerPedidoAsync(red);
                Pedidos.Enqueue(pedido);
                await ResponderAsync(red, Responder(pedido));
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                Console.WriteLine($"  (servidor de prueba: conexión cortada por el cliente: {error.GetType().Name})");
            }
        }
    }

    private async Task<PedidoRecibido> LeerPedidoAsync(NetworkStream red)
    {
        List<byte> leidos = new();
        byte[] buffer = new byte[4096];
        int finDeEncabezados;
        while ((finDeEncabezados = Encoding.ASCII.GetString(leidos.ToArray()).IndexOf(FinDeEncabezados,
                   StringComparison.Ordinal)) < 0)
        {
            int cantidad = await red.ReadAsync(buffer, _fin.Token);
            if (cantidad == 0)
                throw new IOException("Se cerró antes de terminar los encabezados");
            leidos.AddRange(buffer.Take(cantidad));
        }

        string encabezados = Encoding.ASCII.GetString(leidos.ToArray(), 0, finDeEncabezados);
        byte[] cuerpo = await LeerCuerpoAsync(red, leidos.Skip(finDeEncabezados + FinDeEncabezados.Length).ToList(),
            LargoDelCuerpo(encabezados));
        string[] primeraLinea = encabezados.Split("\r\n")[0].Split(' ');
        return new PedidoRecibido(primeraLinea[0], primeraLinea[1], Encoding.UTF8.GetString(cuerpo));
    }

    private async Task<byte[]> LeerCuerpoAsync(NetworkStream red, List<byte> yaLeido, int largo)
    {
        byte[] buffer = new byte[4096];
        while (yaLeido.Count < largo)
        {
            int cantidad = await red.ReadAsync(buffer, _fin.Token);
            if (cantidad == 0)
                throw new IOException("Se cerró antes de terminar el cuerpo");
            yaLeido.AddRange(buffer.Take(cantidad));
        }

        return yaLeido.Take(largo).ToArray();
    }

    private static int LargoDelCuerpo(string encabezados)
    {
        string? linea = encabezados.Split("\r\n")
            .FirstOrDefault(l => l.StartsWith(EncabezadoDeLargo, StringComparison.OrdinalIgnoreCase));
        return linea is null
            ? 0
            : int.Parse(linea[EncabezadoDeLargo.Length..].Trim(), CultureInfo.InvariantCulture);
    }

    private async Task ResponderAsync(NetworkStream red, RespuestaDePrueba respuesta)
    {
        await Task.Delay(respuesta.Demora, _fin.Token);
        string ubicacion = respuesta.Ubicacion is null ? string.Empty : $"Location: {respuesta.Ubicacion}\r\n";
        string texto = $"HTTP/1.1 {respuesta.Estado} Prueba\r\n{ubicacion}Content-Length: 0\r\nConnection: close\r\n\r\n";
        await red.WriteAsync(Encoding.ASCII.GetBytes(texto), _fin.Token);
    }
}
