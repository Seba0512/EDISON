using System.Net;
using Common;
using Contratos.Mensajeria;
using Contratos.Webhooks;
using MySqlConnector;

namespace Servidor;

internal sealed class ConfiguracionServidor
{
    // Un día alcanza de sobra para cualquier demo y queda lejos del máximo que admite Task.Delay
    // (unos 49 días): con más, las esperas fallarían y las reservas quedarían pendientes para siempre.
    private const int PlazoMaximoEnSegundos = 24 * 60 * 60;
    private const string CadenaDeConexionPorDefecto =
        "Server=127.0.0.1;Port=3306;Database=edison;User=edison;Password=edison;CharSet=utf8mb4";

    public IPAddress ListenIp { get; private init; } = IPAddress.None;
    public int ListenPort { get; private init; }
    // Kestrel embebido (§9.4): gRPC solo HTTP/2 sin TLS y el webhook de pagos en otro puerto.
    public int PuertoGrpc { get; private init; }
    public int PuertoWebhook { get; private init; }
    public string ImagesDirectory { get; private init; } = string.Empty;
    public string ReceiptsDirectory { get; private init; } = string.Empty;
    public TimeSpan ReservationTimeout { get; private init; }
    public string MysqlConnectionString { get; private init; } = string.Empty;
    // Un cierre inseguro (ventana cerrada, proceso matado) descarta todos los datos en el arranque
    // siguiente solo si se pide con true. Por defecto se conservan: con ventas, pagos y estadísticas
    // en otras bases, borrar solo esta las dejaría apuntando a reservas que ya no existen (trampa 3).
    public bool BorrarDatosTrasCierreInseguro { get; private init; }
    // Broker de eventos (§11.3). La clave no tiene valor por defecto: sin ella el servidor no arranca.
    public OpcionesRabbit Rabbit { get; private init; } = null!;
    // Secreto compartido con el servidor de pagos para verificar el webhook (§8.3). Obligatorio.
    public FirmaDeWebhook FirmaDelWebhook { get; private init; } = null!;
    // Vacío deshabilita el cambio de precio administrativo en lugar de dejarlo abierto.
    public string TokenDeAdministracion { get; private init; } = string.Empty;
    public IPEndPoint Endpoint => new(ListenIp, ListenPort);

    public static ConfiguracionServidor Cargar()
    {
        ConfiguracionServidor configuracion = new()
        {
            ListenIp = ConfiguracionDeLaAplicacion.LeerDireccion("SERVIDOR_IP_ESCUCHA", "0.0.0.0"),
            ListenPort = ConfiguracionDeLaAplicacion.LeerPuerto("SERVIDOR_PUERTO", 8080),
            PuertoGrpc = ConfiguracionDeLaAplicacion.LeerPuerto("SERVIDOR_PUERTO_GRPC", 5001),
            PuertoWebhook = ConfiguracionDeLaAplicacion.LeerPuerto("SERVIDOR_PUERTO_WEBHOOK", 5002),
            ImagesDirectory = ConfiguracionDeLaAplicacion.Leer("DIRECTORIO_IMAGENES", "imagenes"),
            ReceiptsDirectory = ConfiguracionDeLaAplicacion.Leer(
                "DIRECTORIO_COMPROBANTES", "comprobantes"),
            ReservationTimeout = LeerPlazoDeResolucion(),
            MysqlConnectionString = LeerCadenaDeConexion(),
            BorrarDatosTrasCierreInseguro = ConfiguracionDeLaAplicacion.LeerBooleano(
                "BORRAR_DATOS_TRAS_CIERRE_INSEGURO", false),
            Rabbit = OpcionesRabbit.Cargar(),
            FirmaDelWebhook = LeerFirmaDelWebhook(),
            TokenDeAdministracion = ConfiguracionDeLaAplicacion.Leer("ADMIN_TOKEN", string.Empty).Trim()
        };
        configuracion.ExigirPuertosDistintos();
        return configuracion;
    }

    // Los tres canales escuchan en la misma IP: un puerto repetido fallaría recién al abrir el segundo.
    private void ExigirPuertosDistintos()
    {
        if (new[] { ListenPort, PuertoGrpc, PuertoWebhook }.Distinct().Count() < 3)
        {
            throw new ConfiguracionInvalidaException(
                "SERVIDOR_PUERTO, SERVIDOR_PUERTO_GRPC y SERVIDOR_PUERTO_WEBHOOK deben ser distintos");
        }
    }

    private static FirmaDeWebhook LeerFirmaDelWebhook()
    {
        try
        {
            return new FirmaDeWebhook(ConfiguracionDeLaAplicacion.Leer("WEBHOOK_SECRETO"));
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException($"La variable 'WEBHOOK_SECRETO' no es válida: {excepcion.Message}");
        }
    }

    private static TimeSpan LeerPlazoDeResolucion()
    {
        int plazoEnSegundos = ConfiguracionDeLaAplicacion.LeerEntero("PLAZO_RESERVA_SEGUNDOS", 30);
        if (plazoEnSegundos is <= 0 or > PlazoMaximoEnSegundos)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'PLAZO_RESERVA_SEGUNDOS' debe estar entre 1 y {PlazoMaximoEnSegundos}");
        }

        return TimeSpan.FromSeconds(plazoEnSegundos);
    }

    // Se valida al arrancar: una cadena mal formada se informa como configuración inválida, y no como
    // una excepción de .NET la primera vez que se abre una conexión.
    private static string LeerCadenaDeConexion()
    {
        string cadena = ConfiguracionDeLaAplicacion.Leer("MYSQL_CADENA_CONEXION", CadenaDeConexionPorDefecto);
        try
        {
            _ = new MySqlConnectionStringBuilder(cadena);
            return cadena;
        }
        catch (ArgumentException excepcion)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'MYSQL_CADENA_CONEXION' no es una cadena de conexión válida: {excepcion.Message}");
        }
    }
}
