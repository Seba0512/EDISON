using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using Microsoft.IdentityModel.JsonWebTokens;
using static ServidorWebDeVentas.Tests.Verificaciones;

namespace ServidorWebDeVentas.Tests;

// La API REST del servidor web (§8.1) en proceso: login JWT, catálogo, reservas del token y pagos
// reenviados al servidor de pagos tal cual.
internal static class ApiWebTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("A01 login: 201 con un JWT que trae sub, emisor, audiencia y vencimiento", LoginCorrecto);
        yield return new("A02 login: clave mala 401, datos faltantes 400, SP caído 503", LoginFallido);
        yield return new("A03 logout stateless: 204 con token, 401 sin token o con uno alterado", Logout);
        yield return new("A04 catálogo público con los campos de la §8.1 y 404 si no existe", Catalogo);
        yield return new("A05 reservas: solo con token y siempre las del usuario del token", Reservas);
        yield return new("A06 pagar: se reenvía a pagos con el mismo Bearer y vuelve tal cual", PagarReenvia);
        yield return new("A07 consultas y errores de pagos vuelven tal cual; sin token no se reenvía", ConsultasDePagos);
        yield return new("A08 pagos caído da 503 y un pedido enorme 413", PagosNoDisponible);
    }

    public static async Task<string> IniciarSesionAsync(HttpClient cliente, string usuario = "juan")
    {
        HttpResponseMessage respuesta = await cliente.PostAsJsonAsync("/api/sesiones", new { usuario, clave = "clave" });
        return (await Leer(respuesta)).GetProperty("token").GetString()!;
    }

    private static async Task LoginCorrecto()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        HttpResponseMessage respuesta = await cliente.PostAsJsonAsync("/api/sesiones", new { usuario = " juan ", clave = "clave" });
        JsonElement sesion = await Leer(respuesta);

        Exigir(respuesta.StatusCode == HttpStatusCode.Created
            && respuesta.Headers.Location?.OriginalString == "/api/sesiones/actual", "201 con Location");
        JsonWebToken token = new JsonWebTokenHandler().ReadJsonWebToken(sesion.GetProperty("token").GetString());
        Exigir(token.Subject == "juan" && token.Issuer == "edison" && token.Audiences.Single() == "edison-web"
            && token.Alg == "HS256", "Claims del §13.7");
        DateTime expira = sesion.GetProperty("expiraEn").GetDateTime().ToUniversalTime();
        Exigir(Math.Abs((expira - DateTime.UtcNow.AddMinutes(60)).TotalSeconds) < 30
            && Math.Abs((expira - token.ValidTo).TotalSeconds) < 1, "Vence en 60 minutos y lo informa");
    }

    private static async Task LoginFallido()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        JsonElement problema = await ExigirProblema(
            await cliente.PostAsJsonAsync("/api/sesiones", new { usuario = "juan", clave = "mala" }), HttpStatusCode.Unauthorized);
        Exigir(problema.GetProperty("detail").GetString() == "Usuario o clave incorrectos", "El motivo viene de SP");
        await ExigirProblema(await cliente.PostAsJsonAsync("/api/sesiones", new { usuario = "juan" }), HttpStatusCode.BadRequest);
        await ExigirProblema(await cliente.PostAsJsonAsync("/api/sesiones", new { usuario = " ", clave = "x" }),
            HttpStatusCode.BadRequest);

        web.Principal.AlAutenticar = (_, _) => throw new RpcException(new Status(StatusCode.Unavailable, "detalle interno"));
        JsonElement caido = await ExigirProblema(
            await cliente.PostAsJsonAsync("/api/sesiones", new { usuario = "juan", clave = "clave" }), HttpStatusCode.ServiceUnavailable);
        Exigir(!caido.GetRawText().Contains("detalle interno"), "Un 503 no muestra detalles de adentro");
    }

    private static async Task Logout()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        string token = await IniciarSesionAsync(cliente);
        Exigir((await Pedir(cliente, HttpMethod.Delete, "/api/sesiones/actual", token)).StatusCode == HttpStatusCode.NoContent,
            "Con token: 204");
        Exigir((await cliente.DeleteAsync("/api/sesiones/actual")).StatusCode == HttpStatusCode.Unauthorized, "Sin token: 401");
        Exigir((await Pedir(cliente, HttpMethod.Delete, "/api/sesiones/actual", token + "x")).StatusCode
            == HttpStatusCode.Unauthorized, "Token alterado: 401");
    }

    private static async Task Catalogo()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        JsonElement modelos = await Leer(await cliente.GetAsync("/api/modelos?texto=Model"));
        JsonElement primero = modelos[0];
        Exigir(modelos.GetArrayLength() == 2 && primero.GetProperty("nombre").GetString() == "Model Y"
            && primero.GetProperty("descripcion").GetString() == "SUV eléctrico" && primero.GetProperty("precio").GetInt64() == 52000
            && primero.GetProperty("stockTotal").GetInt32() == 5 && primero.GetProperty("disponibles").GetInt32() == 3
            && primero.GetProperty("fechaEntrega").GetString() == "2026-12-01T00:00:00Z", $"Campos: {primero}");
        Exigir((await Leer(await cliente.GetAsync("/api/modelos/Model%20Y"))).GetProperty("nombre").GetString() == "Model Y",
            "Un modelo por nombre");
        await ExigirProblema(await cliente.GetAsync("/api/modelos/Model%20Z"), HttpStatusCode.NotFound);
    }

    private static async Task Reservas()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        Exigir((await cliente.GetAsync("/api/reservas")).StatusCode == HttpStatusCode.Unauthorized, "Sin token: 401");

        string token = await IniciarSesionAsync(cliente, "juan");
        JsonElement reservas = await Leer(await Pedir(cliente, HttpMethod.Get, "/api/reservas?estado=Confirmada&usuario=andres", token));

        Exigir(web.Principal.ReservasPedidas.Single() == ("juan", "Confirmada"), "Pide las de juan aunque la URL diga otro");
        JsonElement reserva = reservas[0];
        Exigir(reserva.GetProperty("idReserva").GetGuid() == Guid.Parse("aaaaaaaa-1111-4111-8111-111111111111")
            && reserva.GetProperty("modelo").GetString() == "Model Y" && reserva.GetProperty("estado").GetString() == "Confirmada"
            && reserva.GetProperty("precioReservado").GetInt64() == 52000
            && reserva.GetProperty("idPagoEnCurso").ValueKind == JsonValueKind.Null, $"Campos: {reserva}");
    }

    private static async Task PagarReenvia()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        string token = await IniciarSesionAsync(cliente);
        string pedido = "{\"idReserva\":\"aaaaaaaa-1111-4111-8111-111111111111\",\"tarjeta\":\"4111111111111111\"}";
        web.Pagos.Responder = _ =>
        {
            HttpResponseMessage aceptado = PagosFalsos.Json(HttpStatusCode.Accepted, "{\"id\":\"p1\",\"estado\":\"Pendiente\",\"importe\":52000}");
            aceptado.Headers.Location = new Uri("/api/pagos/p1", UriKind.Relative);
            return aceptado;
        };

        HttpResponseMessage respuesta = await Pedir(cliente, HttpMethod.Post, "/api/pagos", token,
            new StringContent(pedido, Encoding.UTF8, "application/json"));

        var recibido = web.Pagos.Recibidos.Single();
        Exigir(recibido.Metodo == HttpMethod.Post && recibido.Ruta == "/api/pagos" && recibido.Autorizacion == $"Bearer {token}"
            && recibido.Cuerpo == pedido, "Pagos recibe el mismo cuerpo y el mismo Bearer");
        Exigir(respuesta.StatusCode == HttpStatusCode.Accepted && respuesta.Headers.Location?.OriginalString == "/api/pagos/p1"
            && respuesta.Content.Headers.ContentType?.MediaType == "application/json"
            && await respuesta.Content.ReadAsStringAsync() == "{\"id\":\"p1\",\"estado\":\"Pendiente\",\"importe\":52000}",
            "El navegador recibe el 202 tal cual");
    }

    private static async Task ConsultasDePagos()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        Exigir((await cliente.GetAsync("/api/pagos")).StatusCode == HttpStatusCode.Unauthorized && web.Pagos.Recibidos.IsEmpty,
            "Sin token no llega a pagos");

        string token = await IniciarSesionAsync(cliente);
        string conflicto = "{\"title\":\"Conflicto\",\"status\":409,\"detail\":\"La reserva ya tiene un pago en curso\"}";
        web.Pagos.Responder = _ => PagosFalsos.Json(HttpStatusCode.Conflict, conflicto, "application/problem+json");
        HttpResponseMessage error = await Pedir(cliente, HttpMethod.Post, "/api/pagos", token,
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Exigir(error.StatusCode == HttpStatusCode.Conflict && error.Content.Headers.ContentType?.MediaType == "application/problem+json"
            && await error.Content.ReadAsStringAsync() == conflicto, "El 409 de pagos vuelve igual");

        web.Pagos.Responder = _ => PagosFalsos.Json(HttpStatusCode.OK, "[]");
        Guid id = Guid.NewGuid();
        await Pedir(cliente, HttpMethod.Get, "/api/pagos", token);
        await Pedir(cliente, HttpMethod.Get, $"/api/pagos/{id}", token);
        string[] rutas = web.Pagos.Recibidos.Select(recibido => recibido.Ruta).ToArray();
        Exigir(rutas.SequenceEqual(new[] { "/api/pagos", "/api/pagos", $"/api/pagos/{id}" })
            && web.Pagos.Recibidos.All(recibido => recibido.Autorizacion == $"Bearer {token}"), "Mismas rutas y Bearer");
    }

    private static async Task PagosNoDisponible()
    {
        await using FabricaWeb web = new();
        HttpClient cliente = web.CreateClient();
        string token = await IniciarSesionAsync(cliente);
        web.Pagos.Responder = _ => throw new HttpRequestException("Connection refused");
        JsonElement problema = await ExigirProblema(await Pedir(cliente, HttpMethod.Get, "/api/pagos", token),
            HttpStatusCode.ServiceUnavailable);
        Exigir(problema.GetProperty("title").GetString() == "Servidor de pagos no disponible", "Informa cuál no responde");

        HttpResponseMessage enorme = await Pedir(cliente, HttpMethod.Post, "/api/pagos", token,
            new StringContent(new string('a', 20_000), Encoding.UTF8, "application/json"));
        Exigir(enorme.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"Un pedido enorme: {(int)enorme.StatusCode}");
    }

    private static async Task<HttpResponseMessage> Pedir(HttpClient cliente, HttpMethod metodo, string ruta, string token,
        HttpContent? contenido = null)
    {
        using HttpRequestMessage pedido = new(metodo, ruta) { Content = contenido };
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await cliente.SendAsync(pedido);
    }

    private static async Task<JsonElement> ExigirProblema(HttpResponseMessage respuesta, HttpStatusCode estado)
    {
        Exigir(respuesta.StatusCode == estado, $"Se esperaba {(int)estado} y llegó {(int)respuesta.StatusCode}");
        Exigir(respuesta.Content.Headers.ContentType?.MediaType == "application/problem+json", "Los errores son ProblemDetails");
        return await Leer(respuesta);
    }

    private static async Task<JsonElement> Leer(HttpResponseMessage respuesta)
    {
        return JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync()).RootElement.Clone();
    }
}
