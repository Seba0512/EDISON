using System.Text;
using Common;
using Contratos.Principal;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ServidorWebDeVentas;
using ServidorWebDeVentas.Api;
using ServidorWebDeVentas.Aplicacion;
using ServidorWebDeVentas.Infraestructura;

// Servidor web de ventas (BFF del navegador, §10.2): sirve el cliente web (wwwroot), login JWT,
// catálogo y reservas por gRPC contra el servidor principal, pagos reenviados al servidor de pagos y
// catálogo en vivo por WebSocket con los eventos de RabbitMQ. Este archivo solo arma las piezas (wiring).
Console.OutputEncoding = Encoding.UTF8;
try
{
    ConfiguracionServidorWebDeVentas configuracion = ConfiguracionServidorWebDeVentas.Cargar();
    await Construir(args, configuracion).RunAsync();
    return 0;
}
catch (ConfiguracionInvalidaException excepcion)
{
    Console.Error.WriteLine($"Configuración inválida: {excepcion.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Servidor web detenido antes de terminar de arrancar.");
    return 0;
}

static WebApplication Construir(string[] args, ConfiguracionServidorWebDeVentas configuracion)
{
    WebApplicationBuilder constructor = WebApplication.CreateBuilder(args);
    ConfigurarKestrel(constructor.WebHost);
    RegistrarAplicacion(constructor.Services, configuracion);
    RegistrarSeguridad(constructor.Services, configuracion.Jwt);
    WebApplication aplicacion = constructor.Build();
    aplicacion.UseExceptionHandler();
    ClienteWeb.Servir(aplicacion);
    aplicacion.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
    aplicacion.UseAuthentication();
    aplicacion.UseAuthorization();
    MapearRutas(aplicacion);
    return aplicacion;
}

// En Docker el puerto lo fija ASPNETCORE_HTTP_PORTS (8080). Fuera de Docker, si no se configuró
// nada, se usa el mismo 8081 que el compose publica en el host.
static void ConfigurarKestrel(ConfigureWebHostBuilder servidorWeb)
{
    servidorWeb.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"))
        && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
    {
        servidorWeb.UseUrls("http://localhost:8081");
    }
}

// Todo singleton: no hay estado por pedido; la central de catálogo la comparten el consumidor de
// RabbitMQ y los WebSocket.
static void RegistrarAplicacion(IServiceCollection servicios, ConfiguracionServidorWebDeVentas configuracion)
{
    servicios.AddSingleton(configuracion.Jwt);
    servicios.AddSingleton<EmisorDeTokens>();
    servicios.AddSingleton(_ => GrpcChannel.ForAddress(configuracion.UrlPrincipalGrpc));
    servicios.AddSingleton(proveedor => new Autenticacion.AutenticacionClient(proveedor.GetRequiredService<GrpcChannel>()));
    servicios.AddSingleton(proveedor => new Catalogo.CatalogoClient(proveedor.GetRequiredService<GrpcChannel>()));
    servicios.AddSingleton(proveedor => new Reservas.ReservasClient(proveedor.GetRequiredService<GrpcChannel>()));
    servicios.AddSingleton<IPrincipalRemoto, PrincipalRemoto>();
    // Sin seguir redirecciones: el Bearer del usuario no tiene que terminar en otro lado.
    servicios.AddHttpClient(PagosRemotos.NombreDelCliente, cliente =>
        {
            cliente.BaseAddress = configuracion.UrlPagos;
            cliente.Timeout = TimeSpan.FromSeconds(10);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
    servicios.AddSingleton<PagosRemotos>();
    servicios.AddSingleton(configuracion.Rabbit);
    servicios.AddSingleton<CentralDeCatalogo>();
    servicios.AddHostedService<ConsumidorDeCatalogo>();
    servicios.AddExceptionHandler<ManejadorDeErrores>();
    servicios.AddProblemDetails();
}

// Valida los tokens que emite este mismo servidor (§13.7). MapInboundClaims = false para que "sub"
// no se renombre (trampa 14) y solo HS256, para que nadie mande un token con otro algoritmo.
static void RegistrarSeguridad(IServiceCollection servicios, OpcionesJwt jwt)
{
    servicios.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(opciones =>
    {
        opciones.MapInboundClaims = false;
        opciones.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Emisor,
            ValidAudience = jwt.Audiencia,
            IssuerSigningKey = jwt.Clave,
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
    servicios.AddAuthorization(opciones => opciones.DefaultPolicy =
        new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .RequireClaim(JwtRegisteredClaimNames.Sub)
            .Build());
}

static void MapearRutas(WebApplication aplicacion)
{
    RouteGroupBuilder api = aplicacion.MapGroup("/api");
    SesionesEndpoints.Mapear(api);
    CatalogoEndpoints.Mapear(api);
    PagosEndpoints.Mapear(api);
    CatalogoWebSocket.Mapear(aplicacion);
}
