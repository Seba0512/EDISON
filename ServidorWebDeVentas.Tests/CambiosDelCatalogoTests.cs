using System.Text.Json;
using Contratos.Eventos;
using Contratos.Mensajeria;
using ServidorWebDeVentas.Aplicacion;
using static ServidorWebDeVentas.Tests.Verificaciones;

namespace ServidorWebDeVentas.Tests;

// Los eventos modelo.* que publica SP (§7.4) se convierten en los mensajes del WebSocket (§8.1).
internal static class CambiosDelCatalogoTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("C01 modelo.actualizado lleva nombre, precio, stock y disponibles", Actualizado);
        yield return new("C02 modelo.eliminado lleva solo el nombre", Eliminado);
        yield return new("C03 una routing key que la web no muestra se ignora", OtraRuta);
    }

    public static EventoRecibido Evento<TEvento>(string ruta, TEvento cuerpo)
    {
        return new EventoRecibido(Guid.NewGuid(), ruta, FormatoDeEvento.Serializar(cuerpo));
    }

    private static Task Actualizado()
    {
        EventoRecibido evento = Evento(RutasDeEventos.ModeloActualizado,
            new ModeloActualizado("Model Y", 52000, 5, 3, DateTime.UtcNow));
        Exigir(CambiosDelCatalogo.IntentarTraducir(evento, out string json), "Se traduce");
        JsonElement mensaje = JsonDocument.Parse(json).RootElement;
        JsonElement modelo = mensaje.GetProperty("modelo");
        Exigir(mensaje.GetProperty("tipo").GetString() == "modelo.actualizado"
            && modelo.GetProperty("nombre").GetString() == "Model Y" && modelo.GetProperty("precio").GetDecimal() == 52000
            && modelo.GetProperty("stockTotal").GetInt32() == 5 && modelo.GetProperty("disponibles").GetInt32() == 3,
            $"Formato de la §8.1: {json}");
        return Task.CompletedTask;
    }

    private static Task Eliminado()
    {
        EventoRecibido evento = Evento(RutasDeEventos.ModeloEliminado, new ModeloEliminado("Model S", DateTime.UtcNow));
        Exigir(CambiosDelCatalogo.IntentarTraducir(evento, out string json)
            && json == "{\"tipo\":\"modelo.eliminado\",\"modelo\":{\"nombre\":\"Model S\"}}", $"Formato de la §8.1: {json}");
        return Task.CompletedTask;
    }

    private static Task OtraRuta()
    {
        EventoRecibido evento = Evento("modelo.imagen", new { modelo = "Model Y" });
        Exigir(!CambiosDelCatalogo.IntentarTraducir(evento, out string json) && json.Length == 0, "No se reenvía");
        return Task.CompletedTask;
    }
}
