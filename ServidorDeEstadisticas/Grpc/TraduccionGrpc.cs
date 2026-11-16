using Google.Protobuf.WellKnownTypes;
using ServidorDeEstadisticas.Dominio;
using EstadisticaGrpc = Contratos.Estadisticas.EstadisticaDeModelo;
using FiltroGrpc = Contratos.Estadisticas.FiltroGeneral;
using GeneralesGrpc = Contratos.Estadisticas.EstadisticasGenerales;
using PuestoGrpc = Contratos.Estadisticas.PosicionDeRanking;

namespace ServidorDeEstadisticas.Grpc;

// Traduce entre el dominio y los mensajes del contrato estadisticas.proto (§6.2). Los importes
// viajan como int64 porque el servidor principal ya los redondea a unidades enteras; el redondeo
// de acá solo protege ante un centavo inesperado.
internal static class TraduccionGrpc
{
    public static EstadisticaGrpc AMensaje(DatosDeEstadistica cifras)
    {
        EstadisticaGrpc mensaje = new()
        {
            Modelo = cifras.Modelo,
            ReservasConfirmadas = cifras.ReservasConfirmadas,
            VentasAcreditadas = cifras.Ventas,
            TotalFacturado = AEntero(cifras.Facturado)
        };
        if (cifras.Actualizada != DateTime.MinValue)
        {
            mensaje.Actualizada = Timestamp.FromDateTime(FechaUtc.Normalizar(cifras.Actualizada));
        }

        return mensaje;
    }

    // Los campos opcionales ausentes significan "sin ese filtro", distinto de un valor en cero.
    public static FiltroDeGenerales ADominio(FiltroGrpc filtro)
    {
        return FiltroDeGenerales.Crear(
            filtro.Desde?.ToDateTime(),
            filtro.Hasta?.ToDateTime(),
            filtro.HasTextoModelo ? filtro.TextoModelo : null,
            filtro.HasTop ? filtro.Top : null);
    }

    public static GeneralesGrpc AMensaje(ResumenGeneral resumen)
    {
        GeneralesGrpc mensaje = new()
        {
            TotalVentas = resumen.TotalVentas,
            Facturacion = AEntero(resumen.Facturacion)
        };
        mensaje.Ranking.AddRange(resumen.Ranking.Select(puesto => new PuestoGrpc
        {
            Puesto = puesto.Puesto,
            Modelo = puesto.Modelo,
            Ventas = puesto.Ventas,
            Facturado = AEntero(puesto.Facturado)
        }));
        return mensaje;
    }

    private static long AEntero(decimal importe)
        => decimal.ToInt64(decimal.Round(importe, 0, MidpointRounding.AwayFromZero));
}
