using Common;
using RabbitMQ.Client;

namespace Contratos.Mensajeria;

// Conexión al broker, igual para el publicador y para todos los consumidores (§11.3). Se lee de
// variables de entorno con valores por defecto que apuntan a localhost, así los ejecutables de
// Windows corren fuera de Docker sin recompilar. La clave no tiene valor por defecto.
// Es una clase y no un record a propósito: el ToString de un record imprimiría la clave en un log.
public sealed class OpcionesRabbit
{
    public const string VariableHost = "RABBITMQ_HOST";
    public const string VariablePuerto = "RABBITMQ_PUERTO";
    public const string VariableUsuario = "RABBITMQ_USUARIO";
    public const string VariableClave = "RABBITMQ_CLAVE";

    private const string HostPorDefecto = "localhost";
    private const int PuertoPorDefecto = 5672;
    private const string UsuarioPorDefecto = "edison";
    private static readonly TimeSpan EsperaEntreReconexiones = TimeSpan.FromSeconds(5);

    public OpcionesRabbit(string host, int puerto, string usuario, string clave)
    {
        Host = host;
        Puerto = puerto;
        Usuario = usuario;
        Clave = clave;
    }

    public string Host { get; }
    public int Puerto { get; }
    public string Usuario { get; }
    private string Clave { get; }

    public static OpcionesRabbit Cargar()
    {
        return new OpcionesRabbit(
            ConfiguracionDeLaAplicacion.LeerHost(VariableHost, HostPorDefecto),
            ConfiguracionDeLaAplicacion.LeerPuerto(VariablePuerto, PuertoPorDefecto),
            ConfiguracionDeLaAplicacion.Leer(VariableUsuario, UsuarioPorDefecto),
            ConfiguracionDeLaAplicacion.Leer(VariableClave));
    }

    // El nombre del cliente aparece en la pestaña Connections del panel: permite ver qué servicio
    // (y qué instancia de comprobantes) está conectado. La recuperación automática reabre la
    // conexión y vuelve a declarar colas y consumidores si el broker se reinicia.
    public ConnectionFactory CrearFabrica(string nombreDelCliente)
    {
        return new ConnectionFactory
        {
            HostName = Host,
            Port = Puerto,
            UserName = Usuario,
            Password = Clave,
            ClientProvidedName = nombreDelCliente,
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = EsperaEntreReconexiones
        };
    }

    public override string ToString() => $"amqp://{Usuario}@{Host}:{Puerto}";
}
