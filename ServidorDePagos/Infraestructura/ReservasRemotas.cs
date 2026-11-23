using Contratos.Principal;
using Grpc.Core;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;

namespace ServidorDePagos.Infraestructura;

// Cliente gRPC del servicio Reservas del servidor principal (§6.1). Cada llamada lleva un deadline
// de 5 s para que un SP colgado no trabe al SGP, y los errores gRPC se traducen según la §6.3.
public sealed class ReservasRemotas : IReservasRemotas
{
    private static readonly TimeSpan PlazoPorLlamada = TimeSpan.FromSeconds(5);

    // Un diccionario y no un switch: agregar un código nuevo no toca el resto (OCP).
    private static readonly Dictionary<StatusCode, Func<RpcException, Exception>> Traducciones = new()
    {
        [StatusCode.InvalidArgument] = error => new DatosInvalidosException(error.Status.Detail, error),
        [StatusCode.NotFound] = error => new RecursoInexistenteException(error.Status.Detail, error),
        [StatusCode.PermissionDenied] = error => new AccesoDenegadoException(error.Status.Detail, error),
        [StatusCode.FailedPrecondition] = error => new DominioException(error.Status.Detail, error),
        [StatusCode.Unavailable] = error =>
            new PrincipalNoDisponibleException("El servidor principal no está disponible", error),
        [StatusCode.DeadlineExceeded] = error =>
            new PrincipalNoDisponibleException("El servidor principal no respondió a tiempo", error)
    };

    private readonly Reservas.ReservasClient _cliente;

    public ReservasRemotas(Reservas.ReservasClient cliente)
    {
        _cliente = cliente;
    }

    public async Task<ReservaAPagar> ReservarParaPagoAsync(PedidoDeReserva pedido, CancellationToken token)
    {
        SolicitudDePago solicitud = new()
        {
            IdReserva = pedido.IdReserva.ToString(),
            Usuario = pedido.Usuario,
            IdPago = pedido.IdPago.ToString()
        };
        ReservaParaPago respuesta = await LlamarAsync(() => _cliente.ReservarParaPagoAsync(
            solicitud, deadline: Vencimiento(), cancellationToken: token).ResponseAsync);
        return new ReservaAPagar(LeerId(respuesta.IdReserva), pedido.Usuario, respuesta.Modelo,
            respuesta.Importe);
    }

    public async Task LiberarPagoAsync(Pago pago, CancellationToken token)
    {
        LiberacionDePago liberacion = new()
        {
            IdReserva = pago.IdReserva.ToString(),
            IdPago = pago.Id.ToString()
        };
        await LlamarAsync(() => _cliente.LiberarPagoAsync(
            liberacion, deadline: Vencimiento(), cancellationToken: token).ResponseAsync);
    }

    private static DateTime Vencimiento()
    {
        return DateTime.UtcNow.Add(PlazoPorLlamada);
    }

    // Los códigos que no están en la tabla (Internal, Unauthenticated...) siguen como RpcException:
    // son fallas del sistema y la API las responde 500 sin detalles.
    private static async Task<T> LlamarAsync<T>(Func<Task<T>> llamada)
    {
        try
        {
            return await llamada();
        }
        catch (RpcException error) when (Traducciones.ContainsKey(error.StatusCode))
        {
            throw Traducciones[error.StatusCode](error);
        }
    }

    private static Guid LeerId(string texto)
    {
        return Guid.TryParse(texto, out Guid id)
            ? id
            : throw new DominioException("El servidor principal devolvió un id de reserva inválido");
    }
}
