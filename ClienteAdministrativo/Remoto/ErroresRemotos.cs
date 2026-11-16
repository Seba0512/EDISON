using Grpc.Core;

namespace ClienteAdministrativo.Remoto;

// Traduce el estado de una llamada gRPC fallida (§6.3) a un mensaje para el administrador. El
// cliente nunca cae por un error remoto: se informa y se vuelve al menú.
internal static class ErroresRemotos
{
    public static string Describir(RpcException error, string servicio)
    {
        return error.StatusCode switch
        {
            StatusCode.Unavailable =>
                $"No se pudo conectar con {servicio}. Verifique que esté en ejecución y su URL.",
            StatusCode.DeadlineExceeded =>
                $"{servicio} no respondió en {PlazoDeLlamada.Duracion.TotalSeconds:0} s. " +
                "Si era un cambio, pudo haberse aplicado: verifíquelo antes de repetirlo.",
            StatusCode.InvalidArgument => $"{servicio} rechazó los datos: {Detalle(error)}",
            StatusCode.Unauthenticated =>
                "El servidor rechazó el token de administración: revise la variable ADMIN_TOKEN.",
            StatusCode.PermissionDenied => $"{servicio} no permite esta operación: {Detalle(error)}",
            StatusCode.NotFound or StatusCode.FailedPrecondition => Detalle(error),
            StatusCode.Unimplemented => $"{servicio} todavía no ofrece esta operación.",
            _ => $"{servicio} devolvió un error inesperado ({error.StatusCode})."
        };
    }

    // El detalle lo arma el servidor en español; si viene vacío se muestra el código.
    private static string Detalle(RpcException error)
        => string.IsNullOrWhiteSpace(error.Status.Detail)
            ? error.StatusCode.ToString()
            : error.Status.Detail;
}
