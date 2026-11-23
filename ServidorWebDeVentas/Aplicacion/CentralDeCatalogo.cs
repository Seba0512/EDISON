using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ServidorWebDeVentas.Aplicacion;

// CWP3: registro de los navegadores con el catálogo abierto y difusión de cada cambio a todos.
// Es el lado "servidor empuja" del WebSocket: el navegador no manda nada, solo escucha.
public sealed class CentralDeCatalogo
{
    private readonly ConcurrentDictionary<Guid, ConexionWeb> _conexiones = new();
    private readonly ILogger<CentralDeCatalogo> _registro;

    public CentralDeCatalogo(ILogger<CentralDeCatalogo> registro)
    {
        _registro = registro;
    }

    public int Conectados => _conexiones.Count;

    // Dura lo que dure la conexión: hasta que el navegador la cierre, se corte o el servidor se apague.
    public async Task AtenderAsync(WebSocket socket, CancellationToken token)
    {
        Guid id = Guid.NewGuid();
        using ConexionWeb conexion = new(socket);
        _conexiones[id] = conexion;
        _registro.LogInformation("Catálogo en vivo: se conectó un navegador ({Conectados} abiertos)", Conectados);
        try
        {
            await conexion.EsperarCierreAsync(token);
        }
        finally
        {
            _conexiones.TryRemove(id, out _);
            await conexion.CerrarAsync();
            _registro.LogInformation("Catálogo en vivo: se fue un navegador ({Conectados} abiertos)", Conectados);
        }
    }

    // Todos a la vez: un navegador lento no demora a los demás. El que falla se da de baja.
    public Task DifundirAsync(string mensajeJson, CancellationToken token)
    {
        byte[] datos = Encoding.UTF8.GetBytes(mensajeJson);
        return Task.WhenAll(_conexiones.Select(par => EnviarAsync(par.Key, par.Value, datos, token)));
    }

    // Cierra todas las conexiones abiertas: cada navegador se reconecta solo y vuelve a cargar el
    // catálogo completo. Sirve cuando esta instancia pudo perderse cambios (broker recuperado).
    public Task ReconectarATodosAsync()
    {
        _registro.LogInformation("Catálogo en vivo: se pide a {Conectados} navegadores que vuelvan a cargar el catálogo", Conectados);
        return Task.WhenAll(_conexiones.Values.Select(CerrarSinFallarAsync));
    }

    // Una conexión que el navegador cerró mientras tanto ya no tiene nada que cerrar.
    private static async Task CerrarSinFallarAsync(ConexionWeb conexion)
    {
        try
        {
            await conexion.CerrarAsync();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task EnviarAsync(Guid id, ConexionWeb conexion, byte[] datos, CancellationToken token)
    {
        try
        {
            await conexion.EnviarAsync(datos, token);
        }
        catch (Exception error) when (error is WebSocketException or ObjectDisposedException)
        {
            _conexiones.TryRemove(id, out _);
            _registro.LogInformation("Catálogo en vivo: se quitó una conexión caída ({Motivo})", error.Message);
        }
    }
}

// Un WebSocket abierto. SendAsync no admite dos envíos simultáneos sobre el mismo socket (trampa 13):
// si llegan dos eventos juntos, el semáforo los pone en fila.
internal sealed class ConexionWeb : IDisposable
{
    private const int TamanioDelBuffer = 1024;
    private static readonly TimeSpan PlazoDeCierre = TimeSpan.FromSeconds(2);

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _envio = new(1, 1);

    public ConexionWeb(WebSocket socket)
    {
        _socket = socket;
    }

    public async Task EnviarAsync(ReadOnlyMemory<byte> datos, CancellationToken token)
    {
        await _envio.WaitAsync(token);
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.SendAsync(datos, WebSocketMessageType.Text, endOfMessage: true, token);
            }
        }
        finally
        {
            _envio.Release();
        }
    }

    // Lo que mande el navegador se descarta: solo importa enterarse de que cerró.
    public async Task EsperarCierreAsync(CancellationToken token)
    {
        byte[] buffer = new byte[TamanioDelBuffer];
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                ValueWebSocketReceiveResult recibido = await _socket.ReceiveAsync(buffer.AsMemory(), token);
                if (recibido.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
            }
        }
        catch (Exception corte) when (corte is WebSocketException or OperationCanceledException)
        {
            // El navegador se fue sin cerrar o el servidor se apaga: se da de baja igual.
        }
    }

    // Cierre ordenado si todavía se puede; si el socket ya se cortó no hay nada que avisar.
    public async Task CerrarAsync()
    {
        using CancellationTokenSource plazo = new(PlazoDeCierre);
        await _envio.WaitAsync(plazo.Token);
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Cierre", plazo.Token);
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
            // Se cerró del otro lado mientras tanto.
        }
        finally
        {
            _envio.Release();
        }
    }

    public void Dispose()
    {
        _envio.Dispose();
    }
}
