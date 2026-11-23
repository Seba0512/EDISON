using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json.Serialization;
using Common;
using Contratos.Principal;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using ServidorDePagos;
using ServidorDePagos.Api;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Dominio.Repositorios;
using ServidorDePagos.Infraestructura;

// Servidor de gestión de pagos (SGP): API REST con JWT (§8.2), cliente gRPC del servidor principal,
// procesamiento simulado y aviso firmado de los acreditados (§8.3). Este archivo solo arma las piezas.
Console.OutputEncoding = Encoding.UTF8;
try
{
    ConfiguracionServidorDePagos configuracion = ConfiguracionServidorDePagos.Cargar();
    await Construir(args, configuracion).RunAsync();
    return 0;
}
catch (ConfiguracionInvalidaException excepcion)
{
    Console.Error.WriteLine($"Configuración inválida: {excepcion.Message}");
    return 1;
}
catch (MySqlException excepcion)
{
    Console.Error.WriteLine($"Error de MySQL en el servidor de pagos: {excepcion.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Servidor de pagos detenido antes de terminar de arrancar.");
    return 0;
}

static WebApplication Construir(string[] args, ConfiguracionServidorDePagos configuracion)
{
    WebApplicationBuilder constructor = WebApplication.CreateBuilder(args);
    ConfigurarKestrel(constructor.WebHost);
    RegistrarAplicacion(constructor.Services, configuracion);
    RegistrarSeguridad(constructor.Services, configuracion.Jwt);
    WebApplication aplicacion = constructor.Build();
    aplicacion.UseAuthentication();
    aplicacion.UseAuthorization();
    aplicacion.MapControllers();
    return aplicacion;
}

// En Docker el puerto lo fija ASPNETCORE_HTTP_PORTS (8080). Fuera de Docker, si no se configuró
// nada, se usa el mismo 8082 que el compose publica en el host, así Postman apunta igual.
static void ConfigurarKestrel(ConfigureWebHostBuilder servidorWeb)
{
    servidorWeb.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"))
        && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
    {
        servidorWeb.UseUrls("http://localhost:8082");
    }
}

// Todo singleton: no hay estado por pedido y los servicios en segundo plano comparten las colas con
// la API. La espera de la base se registra primero, así nada en segundo plano arranca sin base.
static void RegistrarAplicacion(IServiceCollection servicios, ConfiguracionServidorDePagos configuracion)
{
    servicios.AddSingleton(new FabricaDeConexionesMysql(configuracion.CadenaDeConexion));
    servicios.AddHostedService<EsperaDeLaBaseDeDatos>();
    RegistrarPagos(servicios, configuracion);
    RegistrarNotificaciones(servicios, configuracion);
    servicios.AddControllers(opciones => opciones.Filters.Add<FiltroDeExcepciones>())
        .AddJsonOptions(opciones => opciones.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
}

// SGP1 a SGP3: registro contra SP por gRPC y procesamiento simulado.
static void RegistrarPagos(IServiceCollection servicios, ConfiguracionServidorDePagos configuracion)
{
    servicios.AddSingleton<IRepositorioDePagos, MysqlRepositorioDePagos>();
    servicios.AddSingleton(_ => GrpcChannel.ForAddress(configuracion.UrlPrincipalGrpc));
    servicios.AddSingleton(proveedor => new Reservas.ReservasClient(proveedor.GetRequiredService<GrpcChannel>()));
    servicios.AddSingleton<IReservasRemotas, ReservasRemotas>();
    servicios.AddSingleton<IReglaDeAprobacion, AprobacionPorTarjeta>();
    servicios.AddSingleton(configuracion.UrlsDeComprobantePermitidas);
    servicios.AddSingleton<ColaDePagos>();
    servicios.AddSingleton<ServicioDePagos>();
    servicios.AddHostedService(proveedor => new ProcesadorDePagos(
        proveedor.GetRequiredService<ColaDePagos>(), proveedor.GetRequiredService<ServicioDePagos>(),
        configuracion.DemoraDeProcesamiento, proveedor.GetRequiredService<ILogger<ProcesadorDePagos>>()));
}

// SGP4: webhook firmado a SP con reintentos. Timeout corto y sin seguir redirecciones: una
// redirección podría llevar el POST firmado a otro lado.
static void RegistrarNotificaciones(IServiceCollection servicios, ConfiguracionServidorDePagos configuracion)
{
    servicios.AddHttpClient(WebhookDelPrincipal.NombreDelCliente, cliente => cliente.Timeout = TimeSpan.FromSeconds(5))
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
    servicios.AddSingleton<IWebhookDelPrincipal>(proveedor => new WebhookDelPrincipal(
        proveedor.GetRequiredService<IHttpClientFactory>(), configuracion.FirmaDelWebhook,
        configuracion.UrlWebhookPrincipal));
    servicios.AddSingleton<IRepositorioDeNotificaciones, MysqlRepositorioDeNotificaciones>();
    servicios.AddSingleton(PoliticaDeReintentos.PorDefecto);
    servicios.AddSingleton<ColaDeNotificaciones>();
    servicios.AddSingleton<ServicioDeNotificaciones>();
    servicios.AddHostedService(proveedor => new NotificadorDePagos(
        proveedor.GetRequiredService<ServicioDeNotificaciones>(), proveedor.GetRequiredService<ColaDeNotificaciones>(),
        configuracion.NotificacionAutomatica, proveedor.GetRequiredService<ILogger<NotificadorDePagos>>()));
}

// Valida el JWT que emite el servidor web (§13.7). MapInboundClaims = false para que "sub" no se
// renombre (trampa 14) y solo HS256, para que nadie mande un token con otro algoritmo.
static void RegistrarSeguridad(IServiceCollection servicios, OpcionesJwt jwt)
{
    servicios.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(opciones =>
    {
        opciones.MapInboundClaims = false;
        opciones.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Emisor,
            ValidAudience = jwt.Audiencia,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Clave)),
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
