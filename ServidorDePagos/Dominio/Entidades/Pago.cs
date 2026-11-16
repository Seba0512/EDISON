using ServidorDePagos.Dominio.Excepciones;
using ServidorDePagos.Dominio.Reglas;

namespace ServidorDePagos.Dominio.Entidades;

// Un intento de pagar una reserva confirmada por su precio completo (no hay pagos parciales).
// Nace Pendiente y se resuelve una sola vez, Acreditado o Rechazado, según la regla de
// aprobación vigente (SGP2). Que la reserva se pueda pagar lo decide el servidor principal antes
// de crearlo (SGP1); acá solo se exige que lo que confirmó sea coherente.
public sealed class Pago
{
    public Guid Id { get; }

    public Guid IdReserva { get; }

    public string Usuario { get; }

    public string Modelo { get; }

    public decimal Importe { get; }

    public Tarjeta Tarjeta { get; }

    // URL que el comprador pidió avisar al generar el comprobante (SC3). Viaja con la venta.
    public string? UrlWebhook { get; }

    public EstadoDePago Estado { get; private set; }

    // Solo tiene valor si el pago se rechazó.
    public string? MotivoDeRechazo { get; private set; }

    public DateTime Creado { get; }

    public DateTime? Procesado { get; private set; }

    // Cuándo el servidor principal aceptó el aviso de acreditación (SGP4). Lo registra el
    // notificador; el pago solo lo muestra.
    public DateTime? Notificado { get; private set; }

    public bool EstaPendiente => Estado == EstadoDePago.Pendiente;

    public bool EstaRechazado => Estado == EstadoDePago.Rechazado;

    public bool EstaAcreditado => Estado == EstadoDePago.Acreditado;

    private Pago(Guid id, ReservaAPagar reserva, DatosDelPago datos, DateTime creado)
    {
        Id = id;
        IdReserva = reserva.IdReserva;
        Usuario = reserva.Usuario;
        Modelo = reserva.Modelo;
        Importe = reserva.Importe;
        Tarjeta = datos.Tarjeta;
        UrlWebhook = datos.UrlWebhook;
        Estado = EstadoDePago.Pendiente;
        Creado = creado;
    }

    // El id lo elige quien registra antes de crearlo: con ese mismo id aparta la reserva en el
    // servidor principal, así un reintento no deja dos pagos en curso.
    public static Pago Registrar(Guid id, ReservaAPagar reserva, DatosDelPago datos)
    {
        ExigirIdentificador(id, "El identificador del pago no es válido");
        ExigirIdentificador(reserva.IdReserva, "El identificador de la reserva no es válido");
        ExigirTexto(reserva.Usuario, "El pago necesita un usuario");
        ExigirTexto(reserva.Modelo, "El pago necesita el modelo de la reserva");
        if (reserva.Importe <= 0)
        {
            throw new DatosInvalidosException("El importe del pago debe ser mayor que cero");
        }

        ReservaAPagar normalizada = reserva with
        {
            Usuario = reserva.Usuario.Trim(), Modelo = reserva.Modelo.Trim()
        };
        return new Pago(id, normalizada, datos, DateTime.UtcNow);
    }

    // Rehidrata un pago guardado. Las fechas están en UTC: la base las devuelve sin zona.
    internal static Pago Restaurar(LecturaDePago lectura)
    {
        Pago pago = new(lectura.Id,
            new ReservaAPagar(lectura.IdReserva, lectura.Usuario, lectura.Modelo, lectura.Importe),
            new DatosDelPago(Tarjeta.Restaurar(lectura.TarjetaUltimos4), lectura.UrlWebhook),
            DateTime.SpecifyKind(lectura.Creado, DateTimeKind.Utc))
        {
            Estado = lectura.Estado,
            MotivoDeRechazo = lectura.MotivoDeRechazo
        };
        pago.Procesado = EnUtc(lectura.Procesado);
        pago.Notificado = EnUtc(lectura.Notificado);
        return pago;
    }

    public bool FueHechoPor(string nombreUsuario)
    {
        return Usuario.Equals(nombreUsuario?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public bool SePagaConTarjetaTerminadaEn(string digitos)
    {
        return Tarjeta.TerminaEn(digitos);
    }

    // SGP2: la regla decide y el pago aplica el resultado. Resolver dos veces es un error: el
    // primer resultado es el que se notificó o se va a notificar.
    public void Resolver(IReglaDeAprobacion regla)
    {
        if (!EstaPendiente)
        {
            throw new DominioException($"El pago ya fue resuelto y está {Estado}");
        }

        ResultadoDeAprobacion resultado = regla.Evaluar(this);
        Estado = resultado.Aprobado ? EstadoDePago.Acreditado : EstadoDePago.Rechazado;
        MotivoDeRechazo = resultado.MotivoDeRechazo;
        Procesado = DateTime.UtcNow;
    }

    // SGP4: solo un pago acreditado se avisa al servidor principal (también a mano).
    public void ExigirQueSePuedaNotificar()
    {
        if (!EstaAcreditado)
        {
            throw new DominioException($"Solo se notifican pagos acreditados y este está {Estado}");
        }
    }

    public LecturaDePago TomarLectura()
    {
        return new LecturaDePago(Id, IdReserva, Usuario, Modelo, Importe, Tarjeta.UltimosDigitos,
            Estado, MotivoDeRechazo, UrlWebhook, Creado, Procesado, Notificado);
    }

    private static DateTime? EnUtc(DateTime? fecha)
    {
        return fecha is DateTime valor ? DateTime.SpecifyKind(valor, DateTimeKind.Utc) : null;
    }

    private static void ExigirIdentificador(Guid id, string mensaje)
    {
        if (id == Guid.Empty)
        {
            throw new DatosInvalidosException(mensaje);
        }
    }

    private static void ExigirTexto(string? texto, string mensaje)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            throw new DatosInvalidosException(mensaje);
        }
    }
}
