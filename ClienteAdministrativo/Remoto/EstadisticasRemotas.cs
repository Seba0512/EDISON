using System.Runtime.CompilerServices;
using Contratos.Estadisticas;
using Grpc.Core;
using VacioDeEstadisticas = Contratos.Estadisticas.Vacio;

namespace ClienteAdministrativo.Remoto;

// Indirección entre la consola y el stub generado de estadisticas.proto (§6.2): agrega el deadline
// de las unarias y oculta cómo se lee un server streaming.
internal sealed class EstadisticasRemotas
{
    private readonly Estadisticas.EstadisticasClient _cliente;

    public EstadisticasRemotas(Estadisticas.EstadisticasClient cliente)
    {
        _cliente = cliente;
    }

    public async Task<IReadOnlyList<string>> ListarModelosAsync()
    {
        ListaDeNombres lista = await _cliente.ListarModelosAsync(
            new VacioDeEstadisticas(), deadline: PlazoDeLlamada.Vencimiento());
        return lista.Modelos;
    }

    public async Task<EstadisticasGenerales> ObtenerGeneralesAsync(FiltroGeneral filtro)
        => await _cliente.ObtenerGeneralesAsync(filtro, deadline: PlazoDeLlamada.Vencimiento());

    // CA1: primero la cifra actual y después una por cada cambio. Termina cuando el token se
    // cancela (el administrador cortó) o cuando el servidor cierra el stream.
    public IAsyncEnumerable<EstadisticaDeModelo> SeguirAsync(string modelo, CancellationToken token)
    {
        AsyncServerStreamingCall<EstadisticaDeModelo> llamada = _cliente.SeguirModelo(
            new ModeloConsultado { Modelo = modelo }, cancellationToken: token);
        return LeerHastaElFinAsync(llamada, token);
    }

    // La llamada se libera al terminar de leer, también si se corta con una excepción.
    private static async IAsyncEnumerable<EstadisticaDeModelo> LeerHastaElFinAsync(
        AsyncServerStreamingCall<EstadisticaDeModelo> llamada,
        [EnumeratorCancellation] CancellationToken token)
    {
        using (llamada)
        {
            await foreach (EstadisticaDeModelo cifra in llamada.ResponseStream.ReadAllAsync(token))
            {
                yield return cifra;
            }
        }
    }
}
