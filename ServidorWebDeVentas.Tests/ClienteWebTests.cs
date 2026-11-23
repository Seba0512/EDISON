using System.Net;
using System.Text.RegularExpressions;
using static ServidorWebDeVentas.Tests.Verificaciones;

namespace ServidorWebDeVentas.Tests;

// El cliente web (§10.2) lo sirve el mismo servidor que la API: "/" es la página y todo sale de
// wwwroot, sin recursos externos (R5). Lo que hace en el navegador se prueba a mano (plan, §7).
internal static class ClienteWebTests
{
    private static readonly string[] Archivos = { "/", "/app.js", "/estilos.css" };

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("C01 '/' sirve index.html con su app.js y estilos.css, cada uno con su tipo", SirveLaPagina);
        yield return new("C02 los archivos llevan la política de contenido que solo permite el mismo origen", PoliticaDeContenido);
        yield return new("C03 sin recursos externos (R5) y el token en sessionStorage, nunca en localStorage", SinRecursosExternos);
        yield return new("C04 la API y el WebSocket siguen en sus rutas: lo que no existe da 404, no la página", RutasIntactas);
    }

    private static async Task SirveLaPagina()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();

        HttpResponseMessage pagina = await cliente.GetAsync("/");
        string html = await pagina.Content.ReadAsStringAsync();
        Exigir(pagina.StatusCode == HttpStatusCode.OK && pagina.Content.Headers.ContentType?.MediaType == "text/html",
            "'/' devuelve HTML");
        Exigir(html.Contains("src=\"app.js\"") && html.Contains("href=\"estilos.css\""), "La página carga sus dos archivos");
        Exigir(html.Contains("id=\"tabla-catalogo\"") && html.Contains("id=\"tabla-reservas\"")
            && html.Contains("id=\"tabla-pagos\"") && html.Contains("id=\"form-login\""),
            "Las cuatro pantallas de la §10.2: login, catálogo, reservas y pagos");

        HttpResponseMessage script = await cliente.GetAsync("/app.js");
        HttpResponseMessage estilos = await cliente.GetAsync("/estilos.css");
        Exigir(script.StatusCode == HttpStatusCode.OK
            && script.Content.Headers.ContentType?.MediaType == "text/javascript", "app.js como JavaScript");
        Exigir(estilos.StatusCode == HttpStatusCode.OK
            && estilos.Content.Headers.ContentType?.MediaType == "text/css", "estilos.css como CSS");
    }

    private static async Task PoliticaDeContenido()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        foreach (string ruta in Archivos)
        {
            HttpResponseMessage respuesta = await cliente.GetAsync(ruta);
            string politica = string.Join(";", respuesta.Headers.GetValues("Content-Security-Policy"));
            Exigir(politica == Api.ClienteWeb.PoliticaDeContenido && politica.Contains("default-src 'self'")
                && politica.Contains("connect-src 'self'"), $"{ruta} con la política de contenido");
            Exigir(respuesta.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff", $"{ruta} con nosniff");
            Exigir(!respuesta.Headers.Contains("Server"), $"{ruta} sin la cabecera Server");
        }
    }

    private static async Task SinRecursosExternos()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        string html = await cliente.GetStringAsync("/");
        string script = await cliente.GetStringAsync("/app.js");
        string estilos = await cliente.GetStringAsync("/estilos.css");

        Exigir(!Regex.IsMatch(html, @"(src|href)\s*=\s*[""']?\s*(https?:)?//", RegexOptions.IgnoreCase),
            "La página no carga nada de otro sitio");
        Exigir(!Regex.IsMatch(estilos, @"@import|url\(\s*[""']?\s*(https?:)?//", RegexOptions.IgnoreCase),
            "Los estilos no importan fuentes ni imágenes remotas");
        Exigir(!Regex.IsMatch(script, @"https?://", RegexOptions.IgnoreCase), "El script no llama a otro sitio");
        Exigir(script.Contains("sessionStorage.setItem") && !script.Contains("localStorage."),
            "El token se guarda en sessionStorage (§17)");
        Exigir(!script.Contains(".innerHTML"), "Los datos del servidor se escriben con textContent");
        Exigir(script.Contains("/ws/catalogo") && script.Contains("/api/reservas?estado=Confirmada"),
            "Usa el WebSocket y las reservas confirmadas de la §8.1");
    }

    private static async Task RutasIntactas()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        HttpResponseMessage modelos = await cliente.GetAsync("/api/modelos");
        Exigir(modelos.StatusCode == HttpStatusCode.OK
            && modelos.Content.Headers.ContentType?.MediaType == "application/json", "La API sigue respondiendo JSON");
        Exigir((await cliente.GetAsync("/no-existe")).StatusCode == HttpStatusCode.NotFound, "Ruta inexistente: 404");
        Exigir((await cliente.GetAsync("/api/reservas")).StatusCode == HttpStatusCode.Unauthorized,
            "Las reservas siguen pidiendo token");
        Exigir((await cliente.GetAsync("/ws/catalogo")).StatusCode == HttpStatusCode.BadRequest,
            "El WebSocket sin upgrade sigue dando 400");
    }
}
