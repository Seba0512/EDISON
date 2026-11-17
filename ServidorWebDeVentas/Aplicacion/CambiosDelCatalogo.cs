using System.Text.Json;
using Contratos.Eventos;
using Contratos.Mensajeria;

namespace ServidorWebDeVentas.Aplicacion;

// Traduce los eventos modelo.* de RabbitMQ a los mensajes que espera el navegador (§8.1):
//   {"tipo":"modelo.actualizado","modelo":{"nombre","precio","stockTotal","disponibles"}}
//   {"tipo":"modelo.eliminado","modelo":{"nombre"}}
// Un diccionario por routing key y no un switch: un evento nuevo es una entrada más (OCP).
public static class CambiosDelCatalogo
{
    private static readonly JsonSerializerOptions Formato = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, Func<EventoRecibido, object>> Traducciones = new()
    {
        [RutasDeEventos.ModeloActualizado] = evento =>
        {
            ModeloActualizado cambio = evento.Leer<ModeloActualizado>();
            return new MensajeDelCatalogo(RutasDeEventos.ModeloActualizado,
                new { nombre = cambio.Modelo, precio = cambio.Precio, stockTotal = cambio.StockTotal,
                    disponibles = cambio.Disponibles });
        },
        [RutasDeEventos.ModeloEliminado] = evento =>
        {
            ModeloEliminado baja = evento.Leer<ModeloEliminado>();
            return new MensajeDelCatalogo(RutasDeEventos.ModeloEliminado, new { nombre = baja.Modelo });
        }
    };

    // Patrón TryX: un modelo.* que la web no muestra no es un error, simplemente no se reenvía.
    public static bool IntentarTraducir(EventoRecibido evento, out string mensajeJson)
    {
        if (!Traducciones.TryGetValue(evento.Ruta, out Func<EventoRecibido, object>? traducir))
        {
            mensajeJson = string.Empty;
            return false;
        }

        mensajeJson = JsonSerializer.Serialize(traducir(evento), Formato);
        return true;
    }

    private sealed record MensajeDelCatalogo(string Tipo, object Modelo);
}
