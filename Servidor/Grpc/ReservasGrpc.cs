using Contratos.Principal;
using Grpc.Core;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;

namespace Servidor.Grpc;

// Reservas para el canal web y el servidor de pagos (§6.1). El usuario llega en el mensaje: quien
// llama ya lo validó contra su JWT. Las reglas (dueño, estado, un pago por vez) son las del dominio.
internal sealed class ReservasGrpc : Reservas.ReservasBase
{
    private readonly ServicioDeReservas _reservas;

    public ReservasGrpc(ServicioDeReservas reservas)
    {
        _reservas = reservas;
    }

    public override async Task<ListaDeReservas> ListarDeUsuario(ConsultaDeReservas consulta,
        ServerCallContext contexto)
    {
        string usuario = TraduccionGrpc.LeerObligatorio(consulta.Usuario, "usuario");
        EstadoDeReserva? estado = TraduccionGrpc.LeerEstado(consulta.Estado);
        ListaDeReservas lista = new();
        lista.Reservas.AddRange((await _reservas.ConsultarReservasDeAsync(usuario))
            .Where(reserva => estado is null || reserva.Estado == estado)
            .Select(TraduccionGrpc.AReserva));
        return lista;
    }

    public override async Task<ReservaGrpc> ObtenerReserva(ReferenciaDeReserva referencia,
        ServerCallContext contexto)
    {
        Guid idReserva = TraduccionGrpc.LeerId(referencia.IdReserva, "id_reserva");
        return TraduccionGrpc.AReserva(await _reservas.ConsultarReservaAsync(idReserva));
    }

    // SGP1: el importe es el precio reservado, no el vigente (SP1).
    public override async Task<ReservaParaPago> ReservarParaPago(SolicitudDePago solicitud,
        ServerCallContext contexto)
    {
        Guid idReserva = TraduccionGrpc.LeerId(solicitud.IdReserva, "id_reserva");
        Guid idPago = TraduccionGrpc.LeerId(solicitud.IdPago, "id_pago");
        string usuario = TraduccionGrpc.LeerObligatorio(solicitud.Usuario, "usuario");
        LecturaDeReserva reserva = await _reservas.ReservarParaPagoAsync(idReserva, usuario, idPago);
        return new ReservaParaPago
        {
            IdReserva = reserva.Id.ToString(),
            Modelo = reserva.NombreModelo,
            Importe = (long)reserva.PrecioReservado
        };
    }

    public override async Task<Vacio> LiberarPago(LiberacionDePago liberacion, ServerCallContext contexto)
    {
        Guid idReserva = TraduccionGrpc.LeerId(liberacion.IdReserva, "id_reserva");
        Guid idPago = TraduccionGrpc.LeerId(liberacion.IdPago, "id_pago");
        await _reservas.LiberarPagoAsync(idReserva, idPago);
        return new Vacio();
    }
}
