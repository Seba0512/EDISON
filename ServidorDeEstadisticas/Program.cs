using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;

// Servidor de estadísticas (SEC): proyecta los eventos de RabbitMQ en cifras comerciales y las
// expone por gRPC (§10.3). Por ahora solo arranca el host gRPC; el consumidor, la proyección y el
// servicio Estadisticas se suman en los días 2 y 3 del plan.
Console.OutputEncoding = Encoding.UTF8;
const int PuertoGrpcPorDefecto = 5003;

WebApplicationBuilder constructor = WebApplication.CreateBuilder(args);
constructor.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    // gRPC sin TLS (h2c): el endpoint acepta solo HTTP/2, si no el cliente falla (trampa 15).
    kestrel.ConfigureEndpointDefaults(endpoint => endpoint.Protocols = HttpProtocols.Http2);
});
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"))
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    constructor.WebHost.UseUrls($"http://localhost:{PuertoGrpcPorDefecto}");
}

constructor.Services.AddGrpc();
WebApplication aplicacion = constructor.Build();
await aplicacion.RunAsync();
