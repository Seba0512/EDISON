using System.Collections.Concurrent;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Repositorios;

namespace ServidorDePagos.Tests;

// Repositorio en memoria con las mismas reglas que el de MySQL: una reserva con un solo pago
// vigente y la resolución guardada una sola vez.
internal sealed class RepositorioEnMemoria : IRepositorioDePagos
{
    private readonly ConcurrentDictionary<Guid, LecturaDePago> _pagos = new();

    public bool FallarAlAgregar { get; set; }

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
            ? Pago.Restaurar(lectura)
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

    public int Cantidad => _pagos.Count;

    private static Task<IReadOnlyList<Pago>> Listar(IEnumerable<LecturaDePago> lecturas)
    {
        IReadOnlyList<Pago> pagos = lecturas.Select(Pago.Restaurar).ToList();
        return Task.FromResult(pagos);
    }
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
