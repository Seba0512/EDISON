using ClienteAdministrativo;
using ClienteAdministrativo.Remoto;
using Common;
using Contratos.Estadisticas;
using Contratos.Principal;
using Grpc.Core;
using static ClienteAdministrativo.Tests.Verificaciones;

namespace ClienteAdministrativo.Tests;

// Configuración y llamadas unarias: valores por defecto, deadline en cada llamada, el token de
// administración solo donde corresponde y mensajes claros ante cada estado gRPC.
internal static class LlamadasRemotasTests
{
    private const string Token = "token-de-prueba";

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("R01 sin variables apunta a localhost y deshabilita el cambio de precio", SinVariables);
        yield return new("R02 una URL que no es http ni https es configuración inválida", UrlInvalida);
        yield return new("R03 listar modelos de estadísticas lleva deadline de 5 s", DeadlineEnEstadisticas);
        yield return new("R04 cambiar precio envía x-admin-token, deadline, modelo y precio", CambioConToken);
        yield return new("R05 listar el catálogo no envía el token de administración", CatalogoSinToken);
        yield return new("R06 cada estado gRPC se traduce a un mensaje claro", MensajesDeError);
    }

    private static Task SinVariables()
    {
        ConfiguracionClienteAdministrativo configuracion = ConVariables(null, null, null,
            ConfiguracionClienteAdministrativo.Cargar);
        Exigir(configuracion.UrlEstadisticas == new Uri("http://localhost:5003"), "Estadísticas en 5003");
        Exigir(configuracion.UrlPrincipal == new Uri("http://localhost:5001"), "Principal en 5001");
        Exigir(configuracion.TokenDeAdministracion.Length == 0, "Sin token por defecto");
        return Task.CompletedTask;
    }

    private static Task UrlInvalida()
    {
        ConfiguracionInvalidaException error = Excepcion<ConfiguracionInvalidaException>(() =>
            ConVariables("ftp://estadisticas", null, null, ConfiguracionClienteAdministrativo.Cargar));
        Exigir(error.Message.Contains(ConfiguracionClienteAdministrativo.VariableEstadisticas),
            "El mensaje nombra la variable");
        return Task.CompletedTask;
    }

    private static async Task DeadlineEnEstadisticas()
    {
        InvocadorFalso invocador = new() { Responder = _ => new ListaDeNombres { Modelos = { "Model Y" } } };
        IReadOnlyList<string> modelos =
            await new EstadisticasRemotas(new Estadisticas.EstadisticasClient(invocador)).ListarModelosAsync();
        Exigir(modelos.SequenceEqual(new[] { "Model Y" }), "Devuelve los nombres");
        ExigirDeadline(invocador.Llamadas.Single());
    }

    private static async Task CambioConToken()
    {
        InvocadorFalso invocador = new() { Responder = _ => new ModeloGrpc { Nombre = "Model Y", Precio = 52000 } };
        ModeloGrpc actualizado = await Catalogo(invocador, Token).CambiarPrecioAsync("Model Y", 52000);
        LlamadaRegistrada llamada = invocador.Llamadas.Single();
        CambioDePrecio pedido = (CambioDePrecio)llamada.Pedido;
        Exigir(llamada.Metodo == "/edison.principal.Administracion/CambiarPrecio", "Llama a Administracion");
        Exigir(llamada.Encabezados.GetValue(CatalogoAdministrado.EncabezadoDeToken) == Token, "Envía el token");
        Exigir(pedido.Modelo == "Model Y" && pedido.PrecioNuevo == 52000, "Envía modelo y precio");
        Exigir(actualizado.Precio == 52000, "Devuelve el modelo actualizado");
        ExigirDeadline(llamada);
    }

    private static async Task CatalogoSinToken()
    {
        InvocadorFalso invocador = new() { Responder = _ => new ListaDeModelos() };
        await Catalogo(invocador, Token).ListarModelosAsync();
        LlamadaRegistrada llamada = invocador.Llamadas.Single();
        Exigir(llamada.Metodo == "/edison.principal.Catalogo/ListarModelos", "Llama a Catalogo");
        Exigir(llamada.Encabezados.Get(CatalogoAdministrado.EncabezadoDeToken) is null, "El token no viaja");
        Exigir(((FiltroCatalogo)llamada.Pedido).Texto.Length == 0, "Sin filtro: todos los modelos");
        ExigirDeadline(llamada);
    }

    private static Task MensajesDeError()
    {
        const string Servicio = "el servidor de estadísticas";
        Exigir(Mensaje(StatusCode.Unavailable, "", Servicio).Contains(Servicio), "Unavailable nombra el servicio");
        Exigir(Mensaje(StatusCode.Unauthenticated, "", Servicio).Contains("ADMIN_TOKEN"), "Unauthenticated");
        Exigir(Mensaje(StatusCode.InvalidArgument, "Texto largo", Servicio).Contains("Texto largo"),
            "InvalidArgument muestra el motivo del servidor");
        Exigir(Mensaje(StatusCode.DeadlineExceeded, "", Servicio).Contains("pudo haberse aplicado"),
            "DeadlineExceeded advierte que un cambio pudo aplicarse");
        Exigir(Mensaje(StatusCode.NotFound, "No existe el modelo X", Servicio) == "No existe el modelo X",
            "NotFound muestra el motivo tal cual");
        return Task.CompletedTask;
    }

    private static string Mensaje(StatusCode estado, string detalle, string servicio)
        => ErroresRemotos.Describir(new RpcException(new Status(estado, detalle)), servicio);

    private static CatalogoAdministrado Catalogo(InvocadorFalso invocador, string token)
        => new(new Catalogo.CatalogoClient(invocador), new Administracion.AdministracionClient(invocador), token);

    private static void ExigirDeadline(LlamadaRegistrada llamada)
    {
        TimeSpan restante = (llamada.Vencimiento ?? DateTime.MaxValue) - DateTime.UtcNow;
        Exigir(restante > TimeSpan.Zero && restante <= PlazoDeLlamada.Duracion, "La llamada lleva deadline de 5 s");
    }

    // Las variables de entorno son del proceso: se fijan para el caso y se restauran siempre.
    private static T ConVariables<T>(string? estadisticas, string? principal, string? token, Func<T> accion)
    {
        string[] claves =
        {
            ConfiguracionClienteAdministrativo.VariableEstadisticas,
            ConfiguracionClienteAdministrativo.VariablePrincipal,
            ConfiguracionClienteAdministrativo.VariableToken
        };
        string?[] anteriores = claves.Select(Environment.GetEnvironmentVariable).ToArray();
        string?[] nuevas = { estadisticas, principal, token };
        try
        {
            for (int i = 0; i < claves.Length; i++)
                Environment.SetEnvironmentVariable(claves[i], nuevas[i]);
            return accion();
        }
        finally
        {
            for (int i = 0; i < claves.Length; i++)
                Environment.SetEnvironmentVariable(claves[i], anteriores[i]);
        }
    }
}
