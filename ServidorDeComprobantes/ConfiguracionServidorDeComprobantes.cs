using Common;
using Contratos.Mensajeria;
using ServidorDeComprobantes.Dominio;
using ServidorDeComprobantes.Infraestructura;

namespace ServidorDeComprobantes;

// Todo lo que depende del entorno llega por variables de entorno (§11.3) y se valida al arrancar.
// Fuera de Docker los comprobantes quedan en ./comprobantes-venta, junto al ejecutable.
// SC3 viene apagado por defecto: así el servicio no hace ninguna llamada de red fuera de RabbitMQ.
internal sealed class ConfiguracionServidorDeComprobantes
{
    public const string VariableWebhookHabilitado = "COMPROBANTES_WEBHOOK_HABILITADO";
    public const string VariableWebhookUrl = "COMPROBANTES_WEBHOOK_URL";
    public const string VariableHostsPermitidos = "COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS";

    private const string DirectorioPorDefecto = "comprobantes-venta";
    private const int DemoraPorDefectoEnSegundos = 8;
    private const int DemoraMaximaEnSegundos = 300;
    private const char SeparadorDeHosts = ',';
    private static readonly TimeSpan EsperaEntreIntentosDelWebhook = TimeSpan.FromSeconds(1);

    private ConfiguracionServidorDeComprobantes(string directorio, TimeSpan demora, OpcionesRabbit rabbit)
    {
        Directorio = directorio;
        Demora = demora;
        Rabbit = rabbit;
    }

    public string Directorio { get; }
    public TimeSpan Demora { get; }
    public OpcionesRabbit Rabbit { get; }

    // null si SC3 está apagado.
    public OpcionesDeWebhook? Webhook { get; private init; }

    public static ConfiguracionServidorDeComprobantes Cargar()
    {
        return new ConfiguracionServidorDeComprobantes(
            ConfiguracionDeLaAplicacion.Leer("DIRECTORIO_COMPROBANTES_VENTA", DirectorioPorDefecto),
            LeerDemora(),
            OpcionesRabbit.Cargar())
        {
            Webhook = ConfiguracionDeLaAplicacion.LeerBooleano(VariableWebhookHabilitado, false)
                ? LeerWebhook()
                : null
        };
    }

    private static OpcionesDeWebhook LeerWebhook()
    {
        DestinoDeWebhook destino = new(ConfiguracionDeLaAplicacion.Leer(VariableHostsPermitidos, string.Empty)
            .Split(SeparadorDeHosts));
        return new OpcionesDeWebhook(LeerUrlGlobal(destino), destino, EsperaEntreIntentosDelWebhook);
    }

    // La URL global la pone el operador: si no pasa la misma validación que la del usuario, se
    // avisa al arrancar en lugar de descubrirlo con la primera venta.
    private static Uri? LeerUrlGlobal(DestinoDeWebhook destino)
    {
        string url = ConfiguracionDeLaAplicacion.Leer(VariableWebhookUrl, string.Empty).Trim();
        if (url.Length == 0)
        {
            return null;
        }

        string? motivo = destino.Validar(url, out Uri? global);
        return motivo is null
            ? global
            : throw new ConfiguracionInvalidaException($"La variable '{VariableWebhookUrl}' no sirve: {motivo}");
    }

    private static TimeSpan LeerDemora()
    {
        int segundos = ConfiguracionDeLaAplicacion.LeerEntero(
            "COMPROBANTES_DEMORA_SEGUNDOS", DemoraPorDefectoEnSegundos);
        if (segundos is < 0 or > DemoraMaximaEnSegundos)
        {
            throw new ConfiguracionInvalidaException(
                $"La variable 'COMPROBANTES_DEMORA_SEGUNDOS' debe estar entre 0 y {DemoraMaximaEnSegundos}");
        }

        return TimeSpan.FromSeconds(segundos);
    }
}
