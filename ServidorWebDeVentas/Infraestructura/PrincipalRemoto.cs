using Contratos.Principal;
using ServidorWebDeVentas.Aplicacion;

namespace ServidorWebDeVentas.Infraestructura;

// Clientes gRPC de Autenticacion, Catalogo y Reservas del servidor principal (§6.1). Cada llamada
// lleva un deadline de 5 s (§6.3) para que un SP colgado no deje colgado al navegador.
public sealed class PrincipalRemoto : IPrincipalRemoto
{
    private static readonly TimeSpan PlazoPorLlamada = TimeSpan.FromSeconds(5);

    private readonly Autenticacion.AutenticacionClient _autenticacion;
    private readonly Catalogo.CatalogoClient _catalogo;
    private readonly Reservas.ReservasClient _reservas;

    public PrincipalRemoto(Autenticacion.AutenticacionClient autenticacion, Catalogo.CatalogoClient catalogo,
        Reservas.ReservasClient reservas)
    {
        _autenticacion = autenticacion;
        _catalogo = catalogo;
        _reservas = reservas;
    }

    public async Task<string> AutenticarAsync(string usuario, string clave, CancellationToken token)
    {
        UsuarioAutenticado autenticado = await _autenticacion.AutenticarAsync(
            new CredencialesGrpc { Usuario = usuario, Clave = clave },
            deadline: Vencimiento(), cancellationToken: token);
        return autenticado.Usuario;
    }

    public async Task<IReadOnlyList<ModeloDelCatalogo>> ListarModelosAsync(string? texto, CancellationToken token)
    {
        ListaDeModelos lista = await _catalogo.ListarModelosAsync(
            new FiltroCatalogo { Texto = texto?.Trim() ?? string.Empty },
            deadline: Vencimiento(), cancellationToken: token);
        return lista.Modelos.Select(Convertir).ToList();
    }

    public async Task<ModeloDelCatalogo> ObtenerModeloAsync(string nombre, CancellationToken token)
    {
        ModeloGrpc modelo = await _catalogo.ObtenerModeloAsync(new NombreDeModelo { Nombre = nombre },
            deadline: Vencimiento(), cancellationToken: token);
        return Convertir(modelo);
    }

    public async Task<IReadOnlyList<ReservaDelUsuario>> ListarReservasAsync(string usuario, string? estado,
        CancellationToken token)
    {
        ListaDeReservas lista = await _reservas.ListarDeUsuarioAsync(
            new ConsultaDeReservas { Usuario = usuario, Estado = estado?.Trim() ?? string.Empty },
            deadline: Vencimiento(), cancellationToken: token);
        return lista.Reservas.Select(Convertir).ToList();
    }

    private static DateTime Vencimiento()
    {
        return DateTime.UtcNow.Add(PlazoPorLlamada);
    }

    private static ModeloDelCatalogo Convertir(ModeloGrpc modelo)
    {
        return new ModeloDelCatalogo(modelo.Nombre, modelo.Descripcion, modelo.Precio, modelo.StockTotal,
            modelo.Disponibles, modelo.FechaEntrega?.ToDateTime());
    }

    // En proto3 un string vacío es "sin valor": así llega id_pago_en_curso cuando no hay pago.
    private static ReservaDelUsuario Convertir(ReservaGrpc reserva)
    {
        return new ReservaDelUsuario(Guid.Parse(reserva.IdReserva), reserva.Modelo, reserva.Estado,
            reserva.PrecioReservado,
            Guid.TryParse(reserva.IdPagoEnCurso, out Guid idPago) ? idPago : null);
    }
}
