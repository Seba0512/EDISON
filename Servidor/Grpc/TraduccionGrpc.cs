using Contratos.Principal;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Servidor.Dominio.Entidades;

namespace Servidor.Grpc;

// Conversiones entre el dominio y los mensajes del contrato (§6.1), en un solo lugar para que los
// servicios gRPC queden como adaptadores finos. Los precios son enteros en el contrato: el dominio
// ya los redondea al validarlos, así que la conversión no pierde nada.
internal static class TraduccionGrpc
{
    public static ModeloGrpc AModelo(LecturaDeModelo modelo)
    {
        return new ModeloGrpc
        {
            Nombre = modelo.Nombre,
            Descripcion = modelo.Descripcion,
            Precio = (long)modelo.Precio,
            StockTotal = modelo.StockTotal,
            Disponibles = modelo.UnidadesDisponibles,
            // Fecha de calendario sin zona: viaja como medianoche UTC de ese día.
            FechaEntrega = Timestamp.FromDateTime(
                DateTime.SpecifyKind(modelo.FechaEntregaPrometida.Date, DateTimeKind.Utc))
        };
    }

    // En proto3 un string vacío es "sin valor": así viaja id_pago_en_curso cuando no hay pago.
    public static ReservaGrpc AReserva(LecturaDeReserva reserva)
    {
        return new ReservaGrpc
        {
            IdReserva = reserva.Id.ToString(),
            Usuario = reserva.NombreSolicitante,
            Modelo = reserva.NombreModelo,
            Estado = reserva.Estado.ToString(),
            PrecioReservado = (long)reserva.PrecioReservado,
            IdPagoEnCurso = reserva.IdPagoEnCurso?.ToString() ?? string.Empty,
            Creada = Timestamp.FromDateTime(DateTime.SpecifyKind(reserva.FechaCreacion, DateTimeKind.Utc))
        };
    }

    public static Guid LeerId(string texto, string campo)
    {
        return Guid.TryParse(texto, out Guid id) && id != Guid.Empty
            ? id
            : throw ArgumentoInvalido($"El campo {campo} debe ser un identificador válido");
    }

    public static string LeerObligatorio(string texto, string campo)
    {
        return string.IsNullOrWhiteSpace(texto)
            ? throw ArgumentoInvalido($"El campo {campo} es obligatorio")
            : texto.Trim();
    }

    // Estado vacío = todas. Se acepta sin distinguir mayúsculas, pero solo los nombres del enum.
    public static EstadoDeReserva? LeerEstado(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        return System.Enum.TryParse(texto.Trim(), ignoreCase: true, out EstadoDeReserva estado)
               && System.Enum.IsDefined(estado) && !int.TryParse(texto, out _)
            ? estado
            : throw ArgumentoInvalido(
                $"Estado desconocido: use {string.Join(", ", System.Enum.GetNames<EstadoDeReserva>())}");
    }

    public static RpcException ArgumentoInvalido(string detalle)
        => new(new Status(StatusCode.InvalidArgument, detalle));
}
