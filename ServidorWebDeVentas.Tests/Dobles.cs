using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ServidorWebDeVentas.Aplicacion;
using ServidorWebDeVentas.Infraestructura;

namespace ServidorWebDeVentas.Tests;

// Levanta el Program real del servidor web con la configuración por variables de entorno. Cambia el
// servidor principal por un doble y la salida HTTP hacia pagos por un manejador falso. Sin RabbitMQ,
// salvo que la prueba lo pida.
internal sealed class FabricaWeb : WebApplicationFactory<Program>
{
    public const string ClaveJwt = "clave_de_pruebas_del_canal_web_de_32_o_mas";

    private readonly bool _conRabbit;

    public FabricaWeb(bool conRabbit = false)
    {
        _conRabbit = conRabbit;
        Environment.SetEnvironmentVariable("JWT_CLAVE", ClaveJwt);
        Environment.SetEnvironmentVariable("PAGOS_URL", "http://pagos:8080");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RABBITMQ_CLAVE")))
        {
            Environment.SetEnvironmentVariable("RABBITMQ_CLAVE", "sin_rabbit_en_esta_prueba");
        }
    }

    public PrincipalFalso Principal { get; } = new();

    public PagosFalsos Pagos { get; } = new();

    public CentralDeCatalogo Central => Services.GetRequiredService<CentralDeCatalogo>();

    protected override void ConfigureWebHost(IWebHostBuilder constructor)
    {
        constructor.ConfigureTestServices(servicios =>
        {
            servicios.RemoveAll<IPrincipalRemoto>();
            servicios.AddSingleton<IPrincipalRemoto>(Principal);
            servicios.AddHttpClient(PagosRemotos.NombreDelCliente).ConfigurePrimaryHttpMessageHandler(() => Pagos);
            if (!_conRabbit)
            {
                servicios.Remove(servicios.Single(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(ConsumidorDeCatalogo)));
            }
        });
    }
}

// Servidor principal simulado: "juan" con clave "clave"; un catálogo de dos modelos.
internal sealed class PrincipalFalso : IPrincipalRemoto
{
    public static readonly ModeloDelCatalogo ModeloY =
        new("Model Y", "SUV eléctrico", 52000, 5, 3, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

    public Func<string, string, string> AlAutenticar { get; set; } = (usuario, clave) =>
        clave == "clave" ? usuario : throw new RpcException(new Status(StatusCode.Unauthenticated, "Usuario o clave incorrectos"));

    public ConcurrentQueue<(string Usuario, string? Estado)> ReservasPedidas { get; } = new();

    public Task<string> AutenticarAsync(string usuario, string clave, CancellationToken token)
    {
        return Task.FromResult(AlAutenticar(usuario, clave));
    }

    public Task<IReadOnlyList<ModeloDelCatalogo>> ListarModelosAsync(string? texto, CancellationToken token)
    {
        IReadOnlyList<ModeloDelCatalogo> modelos = new[] { ModeloY, new ModeloDelCatalogo("Model 3", "", 41000, 2, 0, null) };
        return Task.FromResult(modelos);
    }

    public Task<ModeloDelCatalogo> ObtenerModeloAsync(string nombre, CancellationToken token)
    {
        return nombre == ModeloY.Nombre
            ? Task.FromResult(ModeloY)
            : throw new RpcException(new Status(StatusCode.NotFound, $"No existe el modelo {nombre}"));
    }

    public Task<IReadOnlyList<ReservaDelUsuario>> ListarReservasAsync(string usuario, string? estado,
        CancellationToken token)
    {
        ReservasPedidas.Enqueue((usuario, estado));
        IReadOnlyList<ReservaDelUsuario> reservas = new[]
        {
            new ReservaDelUsuario(Guid.Parse("aaaaaaaa-1111-4111-8111-111111111111"), "Model Y", "Confirmada", 52000, null)
        };
        return Task.FromResult(reservas);
    }
}

// Servidor de pagos simulado del lado HTTP: anota lo que le llega y responde lo que diga la prueba.
internal sealed class PagosFalsos : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
        _ => Json(HttpStatusCode.OK, "[]");

    public ConcurrentQueue<(HttpMethod Metodo, string Ruta, string? Autorizacion, string Cuerpo)> Recibidos { get; } = new();

    public static HttpResponseMessage Json(HttpStatusCode codigo, string json, string tipo = "application/json")
    {
        HttpResponseMessage respuesta = new(codigo) { Content = new StringContent(json, Encoding.UTF8) };
        respuesta.Content.Headers.ContentType = new MediaTypeHeaderValue(tipo) { CharSet = "utf-8" };
        return respuesta;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage pedido, CancellationToken token)
    {
        string cuerpo = pedido.Content is null ? string.Empty : await pedido.Content.ReadAsStringAsync(token);
        Recibidos.Enqueue((pedido.Method, pedido.RequestUri!.PathAndQuery,
            pedido.Headers.Authorization?.ToString(), cuerpo));
        return Responder(pedido);
    }
}
