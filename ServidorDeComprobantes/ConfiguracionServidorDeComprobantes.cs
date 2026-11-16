using Common;
using Contratos.Mensajeria;

namespace ServidorDeComprobantes;

// Todo lo que depende del entorno llega por variables de entorno (§11.3) y se valida al arrancar.
// Fuera de Docker los comprobantes quedan en ./comprobantes-venta, junto al ejecutable.
internal sealed class ConfiguracionServidorDeComprobantes
{
    private const string DirectorioPorDefecto = "comprobantes-venta";
    private const int DemoraPorDefectoEnSegundos = 8;
    private const int DemoraMaximaEnSegundos = 300;

    private ConfiguracionServidorDeComprobantes(string directorio, TimeSpan demora, OpcionesRabbit rabbit)
    {
        Directorio = directorio;
        Demora = demora;
        Rabbit = rabbit;
    }

    public string Directorio { get; }
    public TimeSpan Demora { get; }
    public OpcionesRabbit Rabbit { get; }

    public static ConfiguracionServidorDeComprobantes Cargar()
    {
        return new ConfiguracionServidorDeComprobantes(
            ConfiguracionDeLaAplicacion.Leer("DIRECTORIO_COMPROBANTES_VENTA", DirectorioPorDefecto),
            LeerDemora(),
            OpcionesRabbit.Cargar());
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
