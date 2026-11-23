using Servidor.Dominio.Entidades;
using Servidor.Dominio.Excepciones;

// Reglas del Obligatorio 3 sobre la reserva: precio congelado, pago en curso y venta (SP1, SGP1).
internal static class ReservaVentaTests
{
    private const decimal PrecioInicial = 100;

    public static IEnumerable<Prueba> Casos()
    {
        yield return new("V01 la reserva conserva el precio de cuando se pidió", PrecioCongelado);
        yield return new("V02 solo el comprador paga y solo una confirmada", PagoSoloDeConfirmadaPropia);
        yield return new("V03 un pago en curso bloquea la cancelación y otro pago", PagoEnCursoBloquea);
        yield return new("V04 liberar el pago vuelve a permitir cancelar", LiberarPago);
        yield return new("V05 la venta es final y sigue ocupando stock", VentaFinal);
        yield return new("V06 la venta exige el pago en curso y el importe reservado", VentaValidaPagoEImporte);
    }

    private static Task PrecioCongelado()
    {
        (Usuario comprador, VehiculoModelo modelo) = Escenario();
        Reserva reserva = new(comprador, modelo);
        modelo.ModificarDatos(Ficha(900), comprador, confirmadas: 0, activas: 1);
        reserva.Confirmar();
        Exigir(modelo.Datos.Precio == 900 && reserva.PrecioReservado == PrecioInicial
            && reserva.PrecioAprobado == PrecioInicial, "El cambio de precio no debe afectar a la reserva hecha");
        return Task.CompletedTask;
    }

    private static async Task PagoSoloDeConfirmadaPropia()
    {
        Reserva pendiente = NuevaReserva(out _);
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => pendiente.ReservarParaPago(Guid.NewGuid(), "comprador")));
        Reserva confirmada = Confirmada();
        await Pruebas.Excepcion<AccesoDenegadoException>(() => Ejecutar(() => confirmada.ReservarParaPago(Guid.NewGuid(), "otro")));
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => confirmada.ReservarParaPago(Guid.Empty, "comprador")));
        Exigir(confirmada.IdPagoEnCurso is null, "Un intento rechazado no deja pago en curso");
    }

    private static async Task PagoEnCursoBloquea()
    {
        Reserva reserva = Confirmada();
        Guid pago = Guid.NewGuid();
        reserva.ReservarParaPago(pago, "COMPRADOR");
        reserva.ReservarParaPago(pago, "comprador");
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => reserva.ReservarParaPago(Guid.NewGuid(), "comprador")));
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(reserva.Cancelar));
        Exigir(reserva.IdPagoEnCurso == pago && reserva.Estado == EstadoDeReserva.Confirmada,
            "Repetir el mismo pago es idempotente y la reserva sigue confirmada");
    }

    private static Task LiberarPago()
    {
        Reserva reserva = Confirmada();
        Guid pago = Guid.NewGuid();
        reserva.ReservarParaPago(pago, "comprador");
        reserva.LiberarPago(Guid.NewGuid());
        Exigir(reserva.IdPagoEnCurso == pago, "Liberar otro pago no toca el pago en curso");
        reserva.LiberarPago(pago);
        reserva.LiberarPago(pago);
        reserva.Cancelar();
        Exigir(reserva.Estado == EstadoDeReserva.Cancelada, "Sin pago en curso se puede cancelar");
        return Task.CompletedTask;
    }

    private static async Task VentaFinal()
    {
        Reserva reserva = Confirmada();
        Guid pago = Guid.NewGuid();
        reserva.ReservarParaPago(pago, "comprador");
        reserva.RegistrarVenta(pago);
        Exigir(reserva.Estado == EstadoDeReserva.Vendida && reserva.IdPagoEnCurso is null && reserva.EstaActiva
            && reserva.TomarDatosDeComprobante() is not null, "La vendida ocupa stock y conserva su comprobante");
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(reserva.Cancelar));
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => reserva.RegistrarVenta(pago)));
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => reserva.ReservarParaPago(Guid.NewGuid(), "comprador")));
    }

    private static async Task VentaValidaPagoEImporte()
    {
        Reserva reserva = Confirmada();
        Guid pago = Guid.NewGuid();
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => reserva.RegistrarVenta(pago)));
        reserva.ReservarParaPago(pago, "comprador");
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => reserva.RegistrarVenta(Guid.NewGuid())));
        await Pruebas.Excepcion<DominioException>(() => Ejecutar(() => _ = new Venta(reserva, pago, 99, DateTime.UtcNow)));
        Venta venta = new(reserva, pago, PrecioInicial, DateTime.UtcNow);
        Exigir(venta.IdReserva == reserva.Id && venta.IdPago == pago && venta.Comprador == "comprador"
            && venta.NombreModelo == "Modelo venta" && venta.Importe == PrecioInicial, "La venta copia los datos de la reserva");
    }

    private static (Usuario, VehiculoModelo) Escenario()
    {
        Usuario comprador = new("comprador", "clave123");
        return (comprador, new VehiculoModelo(Ficha(PrecioInicial), comprador));
    }

    private static FichaDeModelo Ficha(decimal precio)
        => new(new DatosDeModelo("Modelo venta", "prueba", precio, DateTime.Today.AddDays(10), ""), 2);

    private static Reserva NuevaReserva(out VehiculoModelo modelo)
    {
        (Usuario comprador, VehiculoModelo creado) = Escenario();
        modelo = creado;
        return new Reserva(comprador, creado);
    }

    private static Reserva Confirmada()
    {
        Reserva reserva = NuevaReserva(out _);
        reserva.Confirmar();
        return reserva;
    }

    private static Task Ejecutar(Action accion)
    {
        accion();
        return Task.CompletedTask;
    }

    private static void Exigir(bool cumple, string mensaje) => Pruebas.Exigir(cumple, mensaje);
}
