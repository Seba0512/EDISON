using ClienteAdministrativo.Remoto;
using ClienteAdministrativo.Vistas;

namespace ClienteAdministrativo.Opciones;

// CA2: estadísticas generales con filtros opcionales (rango de fechas, texto del modelo y largo
// del ranking). Enter deja cada filtro vacío; solo el fin de la entrada cancela la consulta.
internal sealed class ConsultaDeGenerales
{
    private readonly EstadisticasRemotas _estadisticas;

    public ConsultaDeGenerales(EstadisticasRemotas estadisticas)
    {
        _estadisticas = estadisticas;
    }

    public async Task EjecutarAsync()
    {
        CriteriosDeGenerales? criterios = LeerCriterios();
        if (criterios is null)
            return;

        Presentadores.MostrarGenerales(await _estadisticas.ObtenerGeneralesAsync(criterios.AMensaje()));
    }

    // Un rango invertido se detecta acá y se vuelven a pedir los filtros, sin ir al servidor.
    private static CriteriosDeGenerales? LeerCriterios()
    {
        CriteriosDeGenerales? criterios = LeerFiltros();
        while (criterios?.Error is string error)
        {
            Consola.Error(error);
            criterios = LeerFiltros();
        }

        return criterios;
    }

    private static CriteriosDeGenerales? LeerFiltros()
    {
        Consola.Sutil("Todos los filtros son opcionales: Enter deja el filtro vacío.");
        (bool sinDesde, DateOnly? desde) = LectorDeConsola.LeerOpcional<DateOnly>(
            $"Ventas desde el día ({Formatos.FormatoDeFecha}):", Formatos.Fecha);
        if (sinDesde)
            return null;

        (bool sinHasta, DateOnly? hasta) = LectorDeConsola.LeerOpcional<DateOnly>(
            $"Ventas hasta el día, inclusive ({Formatos.FormatoDeFecha}):", Formatos.Fecha);
        if (sinHasta)
            return null;

        (bool sinTexto, string? texto) = LectorDeConsola.LeerTextoOpcional(
            "Texto contenido en el nombre del modelo:", Formatos.TextoDeModelo);
        if (sinTexto)
            return null;

        (bool sinTop, int? top) = LectorDeConsola.LeerOpcional<int>(
            $"Largo del ranking (1 a {Formatos.TopMaximo}; Enter para 5):", Formatos.Top);
        return sinTop ? null : new CriteriosDeGenerales(desde, hasta, texto, top);
    }
}
