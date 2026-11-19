using Contratos.Eventos;
using Contratos.Mensajeria;
using Servidor;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Servicios;
using Contrato = Contratos.Eventos;

// Eventos que deja cada operación en la outbox (§7.4): qué se publica, con qué datos y cuándo no
// se publica nada. Se leen tal como los recibiría un consumidor, con FormatoDeEvento.
internal static class EventosDeIntegracionTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("E01 confirmar avisa la reserva y la disponibilidad nueva del modelo", ConfirmarAvisa);
        yield return new("E02 cancelar una confirmada devuelve la unidad; una pendiente solo avisa", CancelarAvisa);
        yield return new("E03 alta, modificación y baja de modelos avisan al catálogo", ModelosAvisan);
        yield return new("E04 un rechazo por falta de stock no publica nada", RechazoNoAvisa);
    }

    private static async Task ConfirmarAvisa()
    {
        await using EscenarioDeComprobantes e = new(stock: 2);
        Reserva reserva = await e.Aprobar();
        Exigir(e.Reservas.Eventos.Select(evento => evento.Ruta).SequenceEqual(new[]
            { RutasDeEventos.ReservaConfirmada, RutasDeEventos.ModeloActualizado }), "Confirmar deja dos eventos");
        Contrato.ReservaConfirmada confirmada = Leer<Contrato.ReservaConfirmada>(e.Reservas.Eventos[0]);
        Contrato.ModeloActualizado modelo = Leer<Contrato.ModeloActualizado>(e.Reservas.Eventos[1]);
        Exigir(confirmada.IdReserva == reserva.Id && confirmada.Usuario == "autor" && confirmada.Modelo == "Modelo recibo"
            && confirmada.PrecioReservado == 100 && confirmada.Fecha.Kind == DateTimeKind.Utc, "La confirmación lleva sus datos");
        Exigir(modelo.Modelo == "Modelo recibo" && modelo.StockTotal == 2 && modelo.Disponibles == 1 && modelo.Precio == 100,
            "El modelo se publica con la unidad ya descontada");
        Exigir(e.Reservas.Eventos.Select(evento => evento.Id).Distinct().Count() == 2, "Cada evento tiene su propio id");
    }

    private static async Task CancelarAvisa()
    {
        await using EscenarioDeComprobantes e = new(stock: 2, plazo: TimeSpan.FromMinutes(5));
        Guid pendiente = await e.Servicio.SolicitarReservaAsync("Modelo recibo", e.Usuario);
        await e.Servicio.CancelarReservaAsync(pendiente, e.Usuario);
        Exigir(e.Reservas.Eventos.Count == 1 && !Leer<Contrato.ReservaCancelada>(e.Reservas.Eventos[0]).EstabaConfirmada,
            "Una pendiente cancelada no cambia la disponibilidad");

        await using EscenarioDeComprobantes confirmadas = new(stock: 2);
        Reserva reserva = await confirmadas.Aprobar();
        confirmadas.Reservas.Eventos.Clear();
        await confirmadas.Servicio.CancelarReservaAsync(reserva.Id, confirmadas.Usuario);
        Exigir(confirmadas.Reservas.Eventos.Select(evento => evento.Ruta).SequenceEqual(new[]
            { RutasDeEventos.ReservaCancelada, RutasDeEventos.ModeloActualizado }), "Cancelar una confirmada deja dos eventos");
        Exigir(Leer<Contrato.ReservaCancelada>(confirmadas.Reservas.Eventos[0]).EstabaConfirmada
            && Leer<Contrato.ModeloActualizado>(confirmadas.Reservas.Eventos[1]).Disponibles == 2,
            "La unidad vuelve a estar disponible");
    }

    private static async Task ModelosAvisan()
    {
        string carpeta = Path.Combine(Path.GetTempPath(), "edison-eventos-" + Guid.NewGuid().ToString("N"));
        try
        {
            Usuario creador = new("creador", "clave123");
            VehiculoModelo existente = new(Ficha("Modelo vivo", 100, 3), creador);
            ModelosEnMemoria repositorio = new((existente, 0));
            ServicioDeModelos servicio = new(repositorio, new ReservasEnPrueba(), new CandadoGlobal(), new ImagenesEnDisco(carpeta));
            await servicio.AltaDeModeloAsync(Ficha("Modelo nuevo", 50, 4), creador);
            await servicio.ModificarModeloAsync(Ficha("Modelo vivo", 120, 5), creador);
            await servicio.EliminarModeloAsync("Modelo nuevo", creador);
            Exigir(repositorio.Eventos.Select(evento => evento.Ruta).SequenceEqual(new[]
                { RutasDeEventos.ModeloActualizado, RutasDeEventos.ModeloActualizado, RutasDeEventos.ModeloEliminado }),
                "Alta y modificación actualizan; la baja elimina");
            Contrato.ModeloActualizado alta = Leer<Contrato.ModeloActualizado>(repositorio.Eventos[0]);
            Contrato.ModeloActualizado cambio = Leer<Contrato.ModeloActualizado>(repositorio.Eventos[1]);
            Exigir(alta.Modelo == "Modelo nuevo" && alta.Disponibles == 4 && alta.Precio == 50, "El alta publica todo disponible");
            Exigir(cambio.Precio == 120 && cambio.StockTotal == 5 && cambio.Disponibles == 5,
                "La modificación publica el precio y la disponibilidad nuevos");
            Exigir(Leer<Contrato.ModeloEliminado>(repositorio.Eventos[2]).Modelo == "Modelo nuevo", "La baja nombra al modelo");
        }
        finally
        {
            if (Directory.Exists(carpeta)) Directory.Delete(carpeta, recursive: true);
        }
    }

    private static async Task RechazoNoAvisa()
    {
        await using EscenarioDeComprobantes e = new(stock: 1);
        await e.Aprobar();
        e.Reservas.Eventos.Clear();
        Reserva rechazada = await e.Aprobar();
        Exigir(rechazada.Estado == EstadoDeReserva.Rechazada && e.Reservas.Eventos.Count == 0,
            "Sin stock la reserva se rechaza y no se avisa a nadie");
    }

    private static T Leer<T>(EventoDeIntegracion evento) => FormatoDeEvento.Deserializar<T>(evento.Cuerpo);

    private static FichaDeModelo Ficha(string nombre, decimal precio, int stock)
        => new(new DatosDeModelo(nombre, "prueba", precio, DateTime.Today.AddDays(10), ""), stock);

    private static void Exigir(bool cumple, string mensaje) => Pruebas.Exigir(cumple, mensaje);
}
