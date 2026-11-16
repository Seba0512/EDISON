using Contratos.Webhooks;
using Microsoft.Extensions.Logging.Abstractions;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Entidades;
using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;
using ServidorDePagos.Infraestructura;
using static ServidorDePagos.Tests.Verificaciones;

namespace ServidorDePagos.Tests;

// Casos de uso del SGP con el servidor principal y la base simulados (SGP1, SGP2, SGP3).
internal static class ServicioDePagosTests
{
    private const string Usuario = "juan";
    private const string TarjetaComun = "4111111111111111";
    private const string TarjetaSinFondos = "4111111111110000";

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("S01 registrar aparta la reserva en SP con el id del pago, guarda y encola", Registrar);
        yield return new("S02 datos inválidos no llegan a SP", DatosInvalidosNoLleganASp);
        yield return new("S03 si SP no aparta la reserva no se guarda nada", SpRechaza);
        yield return new("S04 si falla el guardado se libera la reserva en SP", FallaAlGuardarLibera);
        yield return new("S05 procesar acredita o rechaza y libera la reserva rechazada", Procesar);
        yield return new("S06 reprocesar un rechazado reintenta solo la liberación", ReintentaLiberacion);
        yield return new("S07 consultar un pago ajeno o inexistente falla", ConsultarAjenoOInexistente);
        yield return new("S08 los pagos de una reserva ajena no se muestran", PagosDeReservaAjena);
        yield return new("S09 el procesador reencola pendientes al arrancar y procesa los nuevos", Procesador);
        yield return new("S10 el procesador reintenta tras una falla técnica", ProcesadorReintenta);
        yield return new("S11 la URL de webhook del comprobante se valida contra la lista blanca", UrlDeWebhook);
    }

    private static Escenario Armar()
    {
        return new Escenario();
    }

    private static async Task Registrar()
    {
        Escenario escenario = Armar();
        Guid reserva = Guid.NewGuid();
        Pago pago = await escenario.RegistrarAsync(reserva, TarjetaComun, " http://web:8080/x ");

        Exigir(escenario.Reservas.Reservadas.Single() == new PedidoDeReserva(reserva, Usuario, pago.Id),
            "SP recibe la reserva, el usuario del token y el mismo id del pago");
        Exigir(pago.EstaPendiente && pago.Importe == 52000 && pago.Modelo == "Model Y",
            "El pago queda pendiente con el importe y el modelo que devolvió SP");
        Exigir(pago.UrlWebhook == "http://web:8080/x", "La URL se guarda recortada");
        Exigir(escenario.Repositorio.EstadoDe(pago.Id) == EstadoDePago.Pendiente, "Queda guardado");
        Exigir(await escenario.PrimeroEnLaColaAsync() == pago.Id, "Queda en la cola para procesar");
    }

    private static async Task DatosInvalidosNoLleganASp()
    {
        Escenario escenario = Armar();
        await Excepcion<DatosInvalidosException>(() => escenario.RegistrarAsync(Guid.NewGuid(), "4111 1111"));
        await Excepcion<DatosInvalidosException>(() => escenario.RegistrarAsync(Guid.Empty, TarjetaComun));
        await Excepcion<DatosInvalidosException>(() => escenario.RegistrarAsync(
            Guid.NewGuid(), TarjetaComun, "http://web/" + new string('a', 500)));
        Exigir(escenario.Reservas.Reservadas.IsEmpty && escenario.Repositorio.Cantidad == 0,
            "Ni se llama a SP ni se guarda nada");
    }

    private static async Task SpRechaza()
    {
        Escenario escenario = Armar();
        escenario.Reservas.AlReservar = _ => throw new DominioException("La reserva no está confirmada");
        await Excepcion<DominioException>(() => escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun));
        Exigir(escenario.Repositorio.Cantidad == 0 && escenario.Reservas.Liberados.IsEmpty,
            "No se guarda nada ni hay nada que liberar");
    }

    private static async Task FallaAlGuardarLibera()
    {
        Escenario escenario = Armar();
        escenario.Repositorio.FallarAlAgregar = true;
        await Excepcion<InvalidOperationException>(() => escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun));
        Guid idPago = escenario.Reservas.Reservadas.Single().IdPago;
        Exigir(escenario.Reservas.Liberados.SequenceEqual(new[] { idPago }),
            "La reserva apartada para ese pago se libera en SP");
    }

    private static async Task Procesar()
    {
        Escenario escenario = Armar();
        Pago acreditado = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun);
        Pago rechazado = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaSinFondos);
        await escenario.Servicio.ProcesarAsync(acreditado.Id, CancellationToken.None);
        await escenario.Servicio.ProcesarAsync(rechazado.Id, CancellationToken.None);

        Exigir(escenario.Repositorio.EstadoDe(acreditado.Id) == EstadoDePago.Acreditado, "Se acredita");
        Exigir(escenario.Repositorio.EstadoDe(rechazado.Id) == EstadoDePago.Rechazado, "Se rechaza");
        Exigir(escenario.Reservas.Liberados.SequenceEqual(new[] { rechazado.Id }),
            "Solo la reserva del rechazado se libera");
    }

    private static async Task ReintentaLiberacion()
    {
        Escenario escenario = Armar();
        Pago pago = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaSinFondos);
        escenario.Reservas.FallarAlLiberar(1);
        await Excepcion<PrincipalNoDisponibleException>(
            () => escenario.Servicio.ProcesarAsync(pago.Id, CancellationToken.None));
        Exigir(escenario.Repositorio.EstadoDe(pago.Id) == EstadoDePago.Rechazado,
            "El rechazo queda guardado aunque SP no responda");

        await escenario.Servicio.ProcesarAsync(pago.Id, CancellationToken.None);
        Exigir(escenario.Reservas.Liberados.SequenceEqual(new[] { pago.Id }), "La segunda vez se libera");
    }

    private static async Task ConsultarAjenoOInexistente()
    {
        Escenario escenario = Armar();
        Pago pago = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun);
        Exigir((await escenario.Servicio.ConsultarAsync(pago.Id, "JUAN", CancellationToken.None)).Id == pago.Id,
            "El dueño lo consulta sin distinguir mayúsculas");
        await Excepcion<AccesoDenegadoException>(
            () => escenario.Servicio.ConsultarAsync(pago.Id, "andres", CancellationToken.None));
        await Excepcion<RecursoInexistenteException>(
            () => escenario.Servicio.ConsultarAsync(Guid.NewGuid(), Usuario, CancellationToken.None));
    }

    private static async Task PagosDeReservaAjena()
    {
        Escenario escenario = Armar();
        Guid reserva = Guid.NewGuid();
        await escenario.RegistrarAsync(reserva, TarjetaComun);
        IReadOnlyList<Pago> propios = await escenario.Servicio.ListarDeReservaAsync(
            reserva, Usuario, CancellationToken.None);
        Exigir(propios.Count == 1, "El dueño ve el pago de su reserva");
        await Excepcion<AccesoDenegadoException>(
            () => escenario.Servicio.ListarDeReservaAsync(reserva, "andres", CancellationToken.None));
        Exigir((await escenario.Servicio.ListarDeReservaAsync(Guid.NewGuid(), Usuario, CancellationToken.None))
            .Count == 0, "Una reserva sin pagos devuelve la lista vacía");
    }

    private static async Task Procesador()
    {
        Escenario escenario = Armar();
        Pago anterior = PagoTests.Nuevo(TarjetaComun, Usuario);
        escenario.Repositorio.Guardar(anterior);
        ProcesadorDePagos procesador = escenario.NuevoProcesador();
        await procesador.StartAsync(CancellationToken.None);
        try
        {
            Pago nuevo = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaSinFondos);
            await EsperarAsync(() => escenario.Repositorio.EstadoDe(anterior.Id) == EstadoDePago.Acreditado
                && escenario.Repositorio.EstadoDe(nuevo.Id) == EstadoDePago.Rechazado);
        }
        finally
        {
            await procesador.StopAsync(CancellationToken.None);
        }
    }

    private static async Task ProcesadorReintenta()
    {
        Escenario escenario = Armar();
        escenario.Reservas.FallarAlLiberar(2);
        ProcesadorDePagos procesador = escenario.NuevoProcesador();
        await procesador.StartAsync(CancellationToken.None);
        try
        {
            Pago pago = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaSinFondos);
            await EsperarAsync(() => escenario.Reservas.Liberados.Contains(pago.Id));
        }
        finally
        {
            await procesador.StopAsync(CancellationToken.None);
        }
    }

    private static async Task UrlDeWebhook()
    {
        Escenario escenario = new(new PoliticaDeUrlDeWebhook(new[] { "webhook.site", "web" }));
        string[] rechazadas = { "ftp://webhook.site/x", "http://mysql:3306", "http://servidor:5002/webhooks/pagos" };
        foreach (string url in rechazadas)
        {
            await Excepcion<DatosInvalidosException>(() => escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun, url));
        }

        Exigir(escenario.Reservas.Reservadas.IsEmpty, "Una URL rechazada no llega a SP");
        Pago pago = await escenario.RegistrarAsync(Guid.NewGuid(), TarjetaComun, "https://webhook.site/abc");
        Exigir(pago.UrlWebhook == "https://webhook.site/abc", "Una URL de la lista se guarda");
    }

    private sealed class Escenario
    {
        public RepositorioEnMemoria Repositorio { get; } = new();
        public ReservasRemotasFalsas Reservas { get; } = new();
        public ColaDePagos Cola { get; } = new();
        public ServicioDePagos Servicio { get; }

        public Escenario() : this(new PoliticaDeUrlDeWebhook(Array.Empty<string>()))
        {
        }

        public Escenario(PoliticaDeUrlDeWebhook urlsPermitidas)
        {
            Servicio = new ServicioDePagos(Repositorio, Reservas, new AprobacionPorTarjeta(), urlsPermitidas,
                Cola, NullLogger<ServicioDePagos>.Instance);
        }

        public Task<Pago> RegistrarAsync(Guid reserva, string tarjeta, string? url = null)
        {
            return Servicio.RegistrarAsync(Usuario, new PedidoDePago(reserva, tarjeta, url), CancellationToken.None);
        }

        public ProcesadorDePagos NuevoProcesador()
        {
            return new ProcesadorDePagos(Cola, Servicio, TimeSpan.Zero, NullLogger<ProcesadorDePagos>.Instance);
        }

        public async Task<Guid> PrimeroEnLaColaAsync()
        {
            using CancellationTokenSource limite = new(TimeSpan.FromSeconds(2));
            await foreach (Guid idPago in Cola.LeerAsync(limite.Token))
            {
                return idPago;
            }

            throw new InvalidOperationException("La cola está vacía");
        }
    }
}
