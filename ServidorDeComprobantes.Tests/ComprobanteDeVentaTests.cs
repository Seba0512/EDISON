using System.Globalization;
using Contratos.Eventos;
using ServidorDeComprobantes.Dominio;
using static ServidorDeComprobantes.Tests.Verificaciones;

namespace ServidorDeComprobantes.Tests;

// Contenido del comprobante de venta (SC1) y su identidad.
internal static class ComprobanteDeVentaTests
{
    public static readonly DateTime Fecha = new(2026, 11, 20, 15, 4, 5, DateTimeKind.Utc);

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("C01 el texto trae vehículo, comprador, importe, fecha local e instancia", Contenido);
        yield return new("C02 el nombre del archivo depende solo de la fecha UTC y el id de la venta", Nombre);
        yield return new("C03 una venta sin ids, comprador, vehículo o importe se rechaza", Invalidas);
    }

    public static VentaRegistrada Venta(Guid? idVenta = null) => new(idVenta ?? Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), "juan", "Model Y", "SUV eléctrico", 52000m, Fecha, null);

    private static Task Contenido()
    {
        VentaRegistrada venta = Venta();
        string texto = ComprobanteDeVenta.Crear(venta, "comprobantes-1").ArmarTexto();
        string fechaLocal = Fecha.ToLocalTime().ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        string[] lineas =
        {
            "COMPROBANTE DE VENTA", $"Número de venta: {venta.IdVenta:D}", $"Id de la reserva: {venta.IdReserva:D}",
            $"Id del pago: {venta.IdPago:D}", "Vehículo: Model Y — SUV eléctrico", "Comprador: juan",
            "Importe: 52000.00", $"Fecha: {fechaLocal}", "Generado por: comprobantes-1"
        };
        foreach (string linea in lineas)
        {
            Exigir(texto.Contains(linea), $"Falta la línea '{linea}' en:\n{texto}");
        }

        string sinDescripcion = ComprobanteDeVenta.Crear(venta with { DescripcionModelo = "" }, "x").ArmarTexto();
        Exigir(sinDescripcion.Contains("Vehículo: Model Y" + Environment.NewLine), "Sin descripción muestra el modelo");
        return Task.CompletedTask;
    }

    private static Task Nombre()
    {
        Guid id = Guid.NewGuid();
        string nombre = ComprobanteDeVenta.Crear(Venta(id), "a").NombreDeArchivo;
        Exigir(nombre == $"20261120-{id:D}.txt", $"Nombre inesperado: {nombre}");
        Exigir(ComprobanteDeVenta.Crear(Venta(id), "otra-instancia").NombreDeArchivo == nombre,
            "Todas las instancias calculan el mismo nombre");
        return Task.CompletedTask;
    }

    private static Task Invalidas()
    {
        VentaRegistrada valida = Venta();
        VentaRegistrada[] invalidas =
        {
            valida with { IdVenta = Guid.Empty }, valida with { IdPago = Guid.Empty },
            valida with { Usuario = " " }, valida with { Modelo = "" }, valida with { Importe = 0m }
        };
        foreach (VentaRegistrada venta in invalidas)
        {
            Excepcion<ComprobanteInvalidoException>(() => ComprobanteDeVenta.Crear(venta, "a"));
        }

        return Task.CompletedTask;
    }
}
