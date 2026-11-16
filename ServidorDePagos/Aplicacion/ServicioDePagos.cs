using Contratos.Webhooks;
using Microsoft.Extensions.Logging;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Aplicacion;

// Casos de uso de los pagos (Controlador GRASP): orquesta el dominio, el servidor principal y la
// base, sin reglas propias. La API y el procesador en segundo plano solo hablan con esta clase.
public sealed class ServicioDePagos
{
    private readonly IRepositorioDePagos _repositorio;
    private readonly IReservasRemotas _reservas;
    private readonly IReglaDeAprobacion _regla;
    private readonly PoliticaDeUrlDeWebhook _urlsPermitidas;
    private readonly ColaDePagos _cola;
    private readonly ILogger<ServicioDePagos> _registro;

    public ServicioDePagos(IRepositorioDePagos repositorio, IReservasRemotas reservas,
        IReglaDeAprobacion regla, PoliticaDeUrlDeWebhook urlsPermitidas, ColaDePagos cola,
        ILogger<ServicioDePagos> registro)
    {
        _repositorio = repositorio;
        _reservas = reservas;
        _regla = regla;
        _urlsPermitidas = urlsPermitidas;
        _cola = cola;
        _registro = registro;
    }

    // SGP1. Primero se valida lo local (400 sin molestar a nadie), después el servidor principal
    // aparta la reserva con el id del pago y recién entonces se guarda. Si SP dice que no, no se
    // guarda nada.
    public async Task<Pago> RegistrarAsync(string usuario, PedidoDePago pedido, CancellationToken token)
    {
        DatosDelPago datos = ValidarDatos(pedido);
        Guid idPago = Guid.NewGuid();
        ReservaAPagar reserva = await _reservas.ReservarParaPagoAsync(
            new PedidoDeReserva(pedido.IdReserva, usuario, idPago), token);
        Pago pago = Pago.Registrar(idPago, reserva, datos);
        await GuardarOLiberarAsync(pago, token);
        await _cola.EncolarAsync(pago.Id, token);
        return pago;
    }

    public async Task<Pago> ConsultarAsync(Guid idPago, string usuario, CancellationToken token)
    {
        Pago pago = await _repositorio.BuscarAsync(idPago, token)
            ?? throw new RecursoInexistenteException("No existe el pago");
        if (!pago.FueHechoPor(usuario))
        {
            throw new AccesoDenegadoException("El pago es de otro usuario");
        }

        return pago;
    }

    public Task<IReadOnlyList<Pago>> ListarDeUsuarioAsync(string usuario, CancellationToken token)
    {
        return _repositorio.ListarDeUsuarioAsync(usuario, token);
    }

    // SGP3. Todos los pagos de una reserva los hizo su dueño (SP lo exige), así que alcanza con
    // mirar los pagos para no mostrarle a nadie los de otro. Sin pagos, la lista vacía no revela nada.
    public async Task<IReadOnlyList<Pago>> ListarDeReservaAsync(
        Guid idReserva, string usuario, CancellationToken token)
    {
        IReadOnlyList<Pago> pagos = await _repositorio.ListarDeReservaAsync(idReserva, token);
        if (pagos.Any(pago => !pago.FueHechoPor(usuario)))
        {
            throw new AccesoDenegadoException("La reserva es de otro usuario");
        }

        return pagos;
    }

    public Task<IReadOnlyList<Guid>> ListarPendientesAsync(CancellationToken token)
    {
        return _repositorio.ListarPendientesAsync(token);
    }

    // SGP2. Un rechazado libera la reserva en SP. Si eso falla, la excepción sigue de largo y el
    // procesador vuelve a encolar el pago: al reprocesarlo ya está resuelto y solo se reintenta la
    // liberación, que en SP es idempotente.
    public async Task ProcesarAsync(Guid idPago, CancellationToken token)
    {
        Pago? pago = await _repositorio.BuscarAsync(idPago, token);
        if (pago is null)
        {
            _registro.LogWarning("Se pidió procesar el pago {IdPago}, que no existe", idPago);
            return;
        }

        await ResolverSiEstaPendienteAsync(pago, token);
        if (pago.EstaRechazado)
        {
            await _reservas.LiberarPagoAsync(pago, token);
        }
    }

    private async Task ResolverSiEstaPendienteAsync(Pago pago, CancellationToken token)
    {
        if (!pago.EstaPendiente)
        {
            return;
        }

        pago.Resolver(_regla);
        await _repositorio.GuardarResolucionAsync(pago, token);
        _registro.LogInformation("Pago {IdPago} de la reserva {IdReserva}: {Estado}",
            pago.Id, pago.IdReserva, pago.Estado);
    }

    private DatosDelPago ValidarDatos(PedidoDePago pedido)
    {
        if (pedido.IdReserva == Guid.Empty)
        {
            throw new DatosInvalidosException("Falta el identificador de la reserva");
        }

        return new DatosDelPago(Tarjeta.Crear(pedido.Tarjeta), ValidarUrlWebhook(pedido.UrlWebhook));
    }

    // SC3 sin SSRF (§8.4): se rechaza al registrar el pago, antes de que llegue a ningún servidor
    // que le vaya a hacer un POST. Es opcional: vacía significa sin webhook.
    private string? ValidarUrlWebhook(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        string url = texto.Trim();
        return _urlsPermitidas.EsAdmisible(url, out string motivo) ? url : throw new DatosInvalidosException(motivo);
    }

    // SP ya apartó la reserva para este pago. Si no se puede guardar, se le devuelve la reserva para
    // que no quede bloqueada con un pago que no existe; el error original sigue hacia la API.
    private async Task GuardarOLiberarAsync(Pago pago, CancellationToken token)
    {
        try
        {
            await _repositorio.AgregarAsync(pago, token);
        }
        catch (Exception)
        {
            await LiberarSinPropagarAsync(pago);
            throw;
        }
    }

    // Sin el token del pedido: aunque el cliente haya cortado, la reserva se tiene que liberar.
    private async Task LiberarSinPropagarAsync(Pago pago)
    {
        try
        {
            await _reservas.LiberarPagoAsync(pago, CancellationToken.None);
        }
        catch (Exception error)
        {
            _registro.LogError(error,
                "No se pudo liberar la reserva {IdReserva} del pago {IdPago} que no se guardó",
                pago.IdReserva, pago.Id);
        }
    }
}
