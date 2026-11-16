using System.Globalization;
using Contratos.Estadisticas;
using Contratos.Principal;

namespace ClienteAdministrativo.Vistas;

// Formatea para la consola los mensajes que devuelven los servicios gRPC.
internal static class Presentadores
{
    private static readonly bool[] ColumnasDelCatalogo = { true, false, true, true, true };
    private static readonly bool[] ColumnasDelRanking = { true, false, true, true };

    public static void MostrarNombres(IReadOnlyList<string> nombres)
    {
        for (int numero = 1; numero <= nombres.Count; numero++)
            Console.WriteLine($"{numero}. {nombres[numero - 1]}");

        Console.WriteLine();
    }

    public static void MostrarCatalogo(IReadOnlyList<ModeloGrpc> modelos)
    {
        string[][] filas = modelos.Select((modelo, indice) => new[]
        {
            (indice + 1).ToString(CultureInfo.InvariantCulture),
            modelo.Nombre,
            Formatos.Importe(modelo.Precio),
            modelo.Disponibles.ToString(CultureInfo.InvariantCulture),
            modelo.StockTotal.ToString(CultureInfo.InvariantCulture)
        }).ToArray();
        TablaDeConsola.Mostrar(
            new[] { "#", "Modelo", "Precio", "Disponibles", "Stock" }, filas, ColumnasDelCatalogo);
    }

    // Una línea por actualización, con la hora en que llegó: así se ve el seguimiento en vivo.
    public static void MostrarCifra(EstadisticaDeModelo cifra)
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {cifra.Modelo} · " +
                          $"confirmadas {cifra.ReservasConfirmadas} · " +
                          $"ventas {cifra.VentasAcreditadas} · " +
                          $"facturado ${Formatos.Importe(cifra.TotalFacturado)}");
    }

    public static void MostrarGenerales(EstadisticasGenerales generales)
    {
        Consola.Campo("Ventas", generales.TotalVentas.ToString(CultureInfo.InvariantCulture));
        Consola.Campo("Facturación", $"${Formatos.Importe(generales.Facturacion)}");
        Console.WriteLine();
        if (generales.Ranking.Count == 0)
        {
            Consola.Info("No hay ventas que cumplan esos filtros.");
            return;
        }

        string[][] filas = generales.Ranking.Select(puesto => new[]
        {
            puesto.Puesto.ToString(CultureInfo.InvariantCulture),
            puesto.Modelo,
            puesto.Ventas.ToString(CultureInfo.InvariantCulture),
            $"${Formatos.Importe(puesto.Facturado)}"
        }).ToArray();
        TablaDeConsola.Mostrar(
            new[] { "Puesto", "Modelo", "Ventas", "Facturado" }, filas, ColumnasDelRanking);
    }
}
