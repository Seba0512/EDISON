using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Contratos.Mensajeria;

// Abre la conexión al broker esperando a que esté disponible. En Compose el servicio puede arrancar
// antes que RabbitMQ termine de levantar, y fuera de Docker el broker puede no estar todavía: en
// lugar de caerse, el servicio reintenta hasta que lo detengan. Una vez abierta, las caídas
// posteriores las cubre la recuperación automática de la conexión (OpcionesRabbit).
public static class ConexionRabbit
{
    private static readonly TimeSpan EsperaEntreIntentos = TimeSpan.FromSeconds(5);

    public static async Task<IConnection> AbrirAsync(OpcionesRabbit opciones, string nombreDelCliente,
        ILogger log, CancellationToken token)
    {
        ConnectionFactory fabrica = opciones.CrearFabrica(nombreDelCliente);
        while (true)
        {
            try
            {
                IConnection conexion = await fabrica.CreateConnectionAsync(token);
                log.LogInformation("Conectado a RabbitMQ en {Broker}", opciones);
                return conexion;
            }
            catch (BrokerUnreachableException noDisponible)
            {
                log.LogWarning("RabbitMQ no está disponible en {Broker} ({Motivo}); reintento en {Espera} s",
                    opciones, noDisponible.InnerException?.Message ?? noDisponible.Message,
                    EsperaEntreIntentos.TotalSeconds);
                await Task.Delay(EsperaEntreIntentos, token);
            }
        }
    }
}
