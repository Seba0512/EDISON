using Common;
using Contratos.Mensajeria;
using Contratos.Webhooks;
using ServidorDeComprobantes.Infraestructura;

namespace ServidorDeComprobantes;

// Todo lo que depende del entorno llega por variables de entorno (§11.3) y se valida al arrancar.
// Fuera de Docker los comprobantes quedan en ./comprobantes-venta, junto al ejecutable.
// SC3 viene apagado por defecto: así el servicio no hace ninguna llamada de red fuera de RabbitMQ.
internal sealed class ConfiguracionServidorDeComprobantes
{
    public const string VariableWebhookHabilitado = "COMPROBANTES_WEBHOOK_HABILITADO";
    public const string VariableWebhookUrl = "COMPROBANTES_WEBHOOK_URL";
    public const string VariableHostsPermitidos = PoliticaDeUrlDeWebhook.VariableHostsPermitidos;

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
        string[] hosts = ConfiguracionDeLaAplicacion.Leer(VariableHostsPermitidos, string.Empty)
            .Split(SeparadorDeHosts);
        PoliticaDeUrlDeWebhook politica = new(hosts);
        bool hayListaBlanca = hosts.Any(host => !string.IsNullOrWhiteSpace(host));
        return new OpcionesDeWebhook(
            LeerUrlGlobal(politica), politica, hayListaBlanca, EsperaEntreIntentosDelWebhook);
    }

    // La URL global la pone el operador: si no pasa la misma política compartida que la del usuario,
    // se avisa al arrancar en lugar de descubrirlo con la primera venta.
    private static Uri? LeerUrlGlobal(PoliticaDeUrlDeWebhook politica)
    {
        string url = ConfiguracionDeLaAplicacion.Leer(VariableWebhookUrl, string.Empty).Trim();
        if (url.Length == 0)
        {
            return null;
        }

        return politica.EsAdmisible(url, out string motivo)
            ? new Uri(url)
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
