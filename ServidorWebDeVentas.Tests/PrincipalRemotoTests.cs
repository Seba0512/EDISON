using Contratos.Principal;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using ServidorWebDeVentas.Aplicacion;
using ServidorWebDeVentas.Infraestructura;
using static ServidorWebDeVentas.Tests.Verificaciones;

namespace ServidorWebDeVentas.Tests;

// Clientes gRPC del principal (§6.1) contra un CallInvoker falso: qué piden, con qué deadline y cómo
// convierten la respuesta a lo que muestra la web (§8.1).
internal static class PrincipalRemotoTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("G01 Autenticar manda las credenciales con deadline de 5 s", Autenticar);
        yield return new("G02 el catálogo convierte precio, stock y fecha de entrega", ListarModelos);
        yield return new("G03 las reservas piden el usuario y el estado y traen el pago en curso", ListarReservas);
    }

    private static async Task Autenticar()
    {
        InvocadorFalso invocador = new(_ => new UsuarioAutenticado { Usuario = "juan" });
        DateTime antes = DateTime.UtcNow;
        string usuario = await Principal(invocador).AutenticarAsync("juan", "secreta", CancellationToken.None);

        CredencialesGrpc enviadas = (CredencialesGrpc)invocador.UltimoPedido!;
        Exigir(usuario == "juan" && enviadas.Usuario == "juan" && enviadas.Clave == "secreta", "Credenciales tal cual");
        Exigir(invocador.UltimoDeadline is DateTime limite && limite > antes && limite <= DateTime.UtcNow.AddSeconds(5),
            "Lleva deadline de 5 s");
    }

    private static async Task ListarModelos()
    {
        DateTime entrega = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        InvocadorFalso invocador = new(_ => new ListaDeModelos
        {
            Modelos =
            {
                new ModeloGrpc { Nombre = "Model Y", Descripcion = "SUV", Precio = 52000, StockTotal = 5, Disponibles = 0,
                    FechaEntrega = Timestamp.FromDateTime(entrega) },
                new ModeloGrpc { Nombre = "Model 3", Precio = 41000, StockTotal = 2, Disponibles = 2 }
            }
        });

        IReadOnlyList<ModeloDelCatalogo> modelos = await Principal(invocador).ListarModelosAsync(" Model ", CancellationToken.None);

        Exigir(((FiltroCatalogo)invocador.UltimoPedido!).Texto == "Model", "El filtro va recortado");
        Exigir(modelos[0] == new ModeloDelCatalogo("Model Y", "SUV", 52000, 5, 0, entrega),
            "Un agotado se muestra con disponibles = 0");
        Exigir(modelos[1].FechaEntrega is null, "Sin fecha de entrega, null");
        await Principal(invocador).ListarModelosAsync(null, CancellationToken.None);
        Exigir(((FiltroCatalogo)invocador.UltimoPedido!).Texto == string.Empty, "Sin filtro, texto vacío");
    }

    private static async Task ListarReservas()
    {
        Guid conPago = Guid.NewGuid();
        Guid idPago = Guid.NewGuid();
        Guid sinPago = Guid.NewGuid();
        InvocadorFalso invocador = new(_ => new ListaDeReservas
        {
            Reservas =
            {
                new ReservaGrpc { IdReserva = conPago.ToString(), Modelo = "Model Y", Estado = "Confirmada",
                    PrecioReservado = 52000, IdPagoEnCurso = idPago.ToString() },
                new ReservaGrpc { IdReserva = sinPago.ToString(), Modelo = "Model 3", Estado = "Confirmada",
                    PrecioReservado = 41000 }
            }
        });

        IReadOnlyList<ReservaDelUsuario> reservas = await Principal(invocador)
            .ListarReservasAsync("juan", "Confirmada", CancellationToken.None);

        ConsultaDeReservas consulta = (ConsultaDeReservas)invocador.UltimoPedido!;
        Exigir(consulta.Usuario == "juan" && consulta.Estado == "Confirmada", "Pide las del usuario y el estado");
        Exigir(reservas[0] == new ReservaDelUsuario(conPago, "Model Y", "Confirmada", 52000, idPago)
            && reservas[1].IdPagoEnCurso is null, "Sin pago en curso (string vacío en proto3) es null");
    }

    private static PrincipalRemoto Principal(InvocadorFalso invocador)
    {
        return new PrincipalRemoto(new Autenticacion.AutenticacionClient(invocador),
            new Catalogo.CatalogoClient(invocador), new Reservas.ReservasClient(invocador));
    }

    // Responde las llamadas unarias con la función dada y anota el pedido y el deadline.
    private sealed class InvocadorFalso : CallInvoker
    {
        private readonly Func<object, object> _responder;

        public InvocadorFalso(Func<object, object> responder)
        {
            _responder = responder;
        }

        public object? UltimoPedido { get; private set; }

        public DateTime? UltimoDeadline { get; private set; }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            UltimoPedido = request;
            UltimoDeadline = options.Deadline;
            return new AsyncUnaryCall<TResponse>(Task.FromResult((TResponse)_responder(request)),
                Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
            => throw new NotSupportedException();

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
            => throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options)
            => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string? host, CallOptions options)
            => throw new NotSupportedException();
    }
}
