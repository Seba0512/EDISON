using System.Collections.Concurrent;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Tests;

// Base en memoria con las mismas reglas que la de MySQL: una reserva con un solo pago vigente, la
// resolución guardada una sola vez y el aviso al principal creado junto con la acreditación.
internal sealed class RepositorioEnMemoria : IRepositorioDePagos, IRepositorioDeNotificaciones
{
    private readonly ConcurrentDictionary<Guid, LecturaDePago> _pagos = new();
    private readonly ConcurrentDictionary<Guid, Aviso> _avisos = new();

    public bool FallarAlAgregar { get; set; }

    public int Cantidad => _pagos.Count;

    public Task AgregarAsync(Pago pago, CancellationToken token = default)
    {
        if (FallarAlAgregar)
        {
            throw new InvalidOperationException("Base de datos caída (simulada)");
        }

        if (_pagos.Values.Any(otro => otro.IdReserva == pago.IdReserva && otro.Estado != EstadoDePago.Rechazado))
        {
            throw new DominioException("La reserva ya tiene un pago pendiente o acreditado");
        }

        _pagos[pago.Id] = pago.TomarLectura();
        return Task.CompletedTask;
    }

    public Task<Pago?> BuscarAsync(Guid idPago, CancellationToken token = default)
    {
        return Task.FromResult(_pagos.TryGetValue(idPago, out LecturaDePago? lectura)
            ? Restaurar(lectura)
            : null);
    }

    public Task<IReadOnlyList<Pago>> ListarDeReservaAsync(Guid idReserva, CancellationToken token = default)
    {
        return Listar(_pagos.Values.Where(p => p.IdReserva == idReserva).OrderBy(p => p.Creado));
    }

    public Task<IReadOnlyList<Pago>> ListarDeUsuarioAsync(string usuario, CancellationToken token = default)
    {
        return Listar(_pagos.Values
            .Where(p => p.Usuario.Equals(usuario.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Creado));
    }

    public Task<IReadOnlyList<Guid>> ListarPendientesAsync(CancellationToken token = default)
    {
        IReadOnlyList<Guid> ids = _pagos.Values.Where(p => p.Estado == EstadoDePago.Pendiente)
            .Select(p => p.Id).ToList();
        return Task.FromResult(ids);
    }

    public Task GuardarResolucionAsync(Pago pago, CancellationToken token = default)
    {
        if (_pagos[pago.Id].Estado != EstadoDePago.Pendiente)
        {
            throw new DominioException($"El pago {pago.Id} no existe o ya estaba resuelto");
        }

        _pagos[pago.Id] = pago.TomarLectura();
        if (pago.EstaAcreditado)
        {
            _avisos[pago.Id] = new Aviso(0, pago.Procesado, null, null);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<NotificacionPendiente>> ListarVencidasAsync(DateTime ahora, CancellationToken token = default)
    {
        IReadOnlyList<NotificacionPendiente> vencidas = _avisos
            .Where(par => par.Value.Enviado is null && par.Value.ProximoEnvio <= ahora)
            .OrderBy(par => par.Value.ProximoEnvio)
            .Select(par => new NotificacionPendiente(par.Key, par.Value.Intentos)).ToList();
        return Task.FromResult(vencidas);
    }

    public Task<NotificacionPendiente?> BuscarPendienteAsync(Guid idPago, CancellationToken token = default)
    {
        return Task.FromResult(_avisos.TryGetValue(idPago, out Aviso? aviso) && aviso.Enviado is null
            ? new NotificacionPendiente(idPago, aviso.Intentos)
            : null);
    }

    public Task MarcarEnviadaAsync(Guid idPago, DateTime enviado, CancellationToken token = default)
    {
        _avisos[idPago] = _avisos[idPago] with { Enviado = enviado, ProximoEnvio = null, Error = null };
        return Task.CompletedTask;
    }

    public Task ReprogramarAsync(NotificacionPendiente notificacion, DateTime proximoEnvio, string error,
        CancellationToken token = default)
    {
        _avisos[notificacion.IdPago] = _avisos[notificacion.IdPago] with
        {
            Intentos = notificacion.Intentos, ProximoEnvio = proximoEnvio, Error = error
        };
        return Task.CompletedTask;
    }

    public Task DescartarAsync(Guid idPago, string error, CancellationToken token = default)
    {
        Aviso aviso = _avisos.GetValueOrDefault(idPago) ?? new Aviso(0, null, null, null);
        _avisos[idPago] = aviso with { Intentos = aviso.Intentos + 1, ProximoEnvio = null, Error = error };
        return Task.CompletedTask;
    }

    public Task ProgramarAhoraAsync(Guid idPago, DateTime ahora, CancellationToken token = default)
    {
        _avisos[idPago] = new Aviso(0, ahora, null, null);
        return Task.CompletedTask;
    }

    public void Guardar(Pago pago)
    {
        _pagos[pago.Id] = pago.TomarLectura();
    }

    public EstadoDePago EstadoDe(Guid idPago)
    {
        return _pagos[idPago].Estado;
    }

    public Aviso? AvisoDe(Guid idPago)
    {
        return _avisos.GetValueOrDefault(idPago);
    }

    private Pago Restaurar(LecturaDePago lectura)
    {
        return Pago.Restaurar(lectura with { Notificado = AvisoDe(lectura.Id)?.Enviado });
    }

    private Task<IReadOnlyList<Pago>> Listar(IEnumerable<LecturaDePago> lecturas)
    {
        IReadOnlyList<Pago> pagos = lecturas.Select(Restaurar).ToList();
        return Task.FromResult(pagos);
    }

    internal sealed record Aviso(int Intentos, DateTime? ProximoEnvio, DateTime? Enviado, string? Error);
}

// Servidor principal simulado: por defecto aparta cualquier reserva por 52000. Cada prueba puede
// cambiar la respuesta (por ejemplo, lanzar la excepción que traduciría ReservasRemotas).
internal sealed class ReservasRemotasFalsas : IReservasRemotas
{
    private int _fallasAlLiberar;

    public Func<PedidoDeReserva, ReservaAPagar> AlReservar { get; set; } =
        pedido => new ReservaAPagar(pedido.IdReserva, pedido.Usuario, "Model Y", 52000);

    public ConcurrentQueue<PedidoDeReserva> Reservadas { get; } = new();

    public ConcurrentQueue<Guid> Liberados { get; } = new();

    public void FallarAlLiberar(int veces)
    {
        _fallasAlLiberar = veces;
    }

    public Task<ReservaAPagar> ReservarParaPagoAsync(PedidoDeReserva pedido, CancellationToken token)
    {
        Reservadas.Enqueue(pedido);
        return Task.FromResult(AlReservar(pedido));
    }

    public Task LiberarPagoAsync(Pago pago, CancellationToken token)
    {
        if (Interlocked.Decrement(ref _fallasAlLiberar) >= 0)
        {
            throw new PrincipalNoDisponibleException("SP caído (simulado)", new TimeoutException());
        }

        Liberados.Enqueue(pago.Id);
        return Task.CompletedTask;
    }
}

// Webhook de SP simulado: anota cada aviso y responde lo que se le haya encolado (por defecto, 200).
internal sealed class WebhookFalso : IWebhookDelPrincipal
{
    private readonly ConcurrentQueue<ResultadoDeEntrega> _respuestas = new();

    public ConcurrentQueue<AvisoDePagoAcreditado> Recibidos { get; } = new();

    public void Responder(params ResultadoDeEntrega[] respuestas)
    {
        foreach (ResultadoDeEntrega respuesta in respuestas)
        {
            _respuestas.Enqueue(respuesta);
        }
    }

    public Task<ResultadoDeEntrega> EnviarAsync(AvisoDePagoAcreditado aviso, CancellationToken token)
    {
        Recibidos.Enqueue(aviso);
        return Task.FromResult(_respuestas.TryDequeue(out ResultadoDeEntrega? respuesta)
            ? respuesta
            : ResultadoDeEntrega.Exito());
    }
}
