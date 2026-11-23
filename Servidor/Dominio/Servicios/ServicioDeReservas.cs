using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;

namespace Servidor.Dominio.Servicios;

// Ciclo de vida de las reservas: solicitud, resolución diferida y cancelación.
public class ServicioDeReservas
{
    private readonly IRepositorioDeReservas _reservas;
    private readonly IRepositorioDeModelos _modelos;
    private readonly CandadoGlobal _candado;
    private readonly IGeneradorDeComprobantes _comprobantes;
    private readonly ResolutorDeReservas _resolutor;
    // Toda reserva se resuelve este tiempo después de pedirla. Llega por configuración.
    private readonly TimeSpan _plazoDeResolucion;
    private readonly CancellationToken _apagado;
    private static readonly TimeSpan TiempoDeRecuperacion = TimeSpan.FromSeconds(5);

    public ServicioDeReservas(
        IRepositorioDeReservas reservas,
        IRepositorioDeModelos modelos,
        CandadoGlobal candado,
        IGeneradorDeComprobantes comprobantes,
        TimeSpan plazoDeResolucion,
        CancellationToken apagado)
    {
        _reservas = reservas;
        _modelos = modelos;
        _candado = candado;
        _comprobantes = comprobantes;
        _plazoDeResolucion = plazoDeResolucion;
        _apagado = apagado;
        _resolutor = new ResolutorDeReservas(ResolverReservaAsync, apagado);
    }

    // Con la base persistente, un reinicio no puede dejar reservas pendientes para siempre: las
    // que quedaron esperando se reprograman con la demora que les falte, en UTC.
    public async Task ReprogramarPendientesAsync()
    {
        IReadOnlyList<Reserva> pendientes = await _reservas.ListarPendientesAsync();
        foreach (Reserva reserva in pendientes)
        {
            TimeSpan demora = reserva.FechaCreacion + _plazoDeResolucion - DateTime.UtcNow;
            _resolutor.Programar(reserva.Id, demora > TimeSpan.Zero ? demora : TimeSpan.Zero);
        }

        if (pendientes.Count > 0)
        {
            Console.WriteLine($"{pendientes.Count} reserva(s) pendiente(s) reprogramada(s).");
        }
    }

    // Parte del cierre: con el token de apagado ya cancelado, espera con un tope a las reservas que
    // estaban confirmándose, para que el proceso no termine con un comprobante a medio escribir.
    public async Task<bool> EsperarResolucionesEnCursoAsync(TimeSpan esperaMaxima)
    {
        try
        {
            await _resolutor.EsperarResolucionesEnCursoAsync().WaitAsync(esperaMaxima);
            return true;
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("Hay reservas que no terminaron de resolverse antes del cierre.");
            return false;
        }
    }

    // Solo lee aprobaciones persistidas y publica archivos. No toma el candado del dominio,
    // ni modifica reservas ni registra compras. El límite evita reintentos sin fin durante el arranque.
    public async Task RecuperarComprobantesAsync(CancellationToken token = default)
    {
        using CancellationTokenSource limite = CancellationTokenSource.CreateLinkedTokenSource(token);
        limite.CancelAfter(TiempoDeRecuperacion);
        try
        {
            IReadOnlyList<Reserva> reservas = await _reservas.ListarParaComprobantesAsync(limite.Token);
            List<DatosDeComprobante> comprobantes = new();
            int sinDatos = 0;
            foreach (Reserva reserva in reservas)
            {
                limite.Token.ThrowIfCancellationRequested();
                DatosDeComprobante? comprobante = reserva.TomarDatosDeComprobante();
                if (comprobante is null)
                {
                    sinDatos++;
                    continue;
                }

                comprobantes.Add(comprobante);
            }

            if (sinDatos > 0)
            {
                Console.Error.WriteLine(
                    $"{sinDatos} reserva(s) confirmada(s) o cancelada(s) sin datos históricos de aprobación: " +
                    "no se reconstruyen sus comprobantes. Una cancelada pudo no haber sido aprobada.");
            }

            await _comprobantes.RecuperarAsync(comprobantes, limite.Token);
        }
        catch (OperationCanceledException) when (limite.IsCancellationRequested && !token.IsCancellationRequested)
        {
            Console.Error.WriteLine(
                "La recuperación de comprobantes agotó su tiempo de arranque. Se reanudará al iniciar nuevamente.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception excepcion)
        {
            Console.Error.WriteLine(
                $"No se pudieron recuperar los comprobantes; se reintentará al iniciar nuevamente: {excepcion.Message}");
            token.ThrowIfCancellationRequested();
        }
    }

    public async Task<Guid> SolicitarReservaAsync(string nombreModelo, Usuario solicitante)
    {
        Reserva reserva;
        await _candado.TomarAsync();
        try
        {
            VehiculoModelo modelo = await _modelos.ObtenerAsync(nombreModelo);
            reserva = new Reserva(solicitante, modelo);
            await _reservas.AgregarAsync(reserva, Actividad.ReservaCreada(modelo.Nombre));
            // Se registra antes de liberar el candado: una cancelación posterior encuentra su CTS.
            // La espera es un Task.Delay cancelable y no ocupa ningún hilo mientras dura.
            _resolutor.Programar(reserva.Id, _plazoDeResolucion);
        }
        finally
        {
            _candado.Liberar();
        }

        return reserva.Id;
    }

    public async Task CancelarReservaAsync(Guid idReserva, Usuario solicitante)
    {
        await _candado.TomarAsync();
        try
        {
            Reserva reserva = await _reservas.BuscarAsync(idReserva)
                ?? throw new RecursoInexistenteException($"No existe la reserva {idReserva}");
            if (!reserva.FueHechaPor(solicitante.NombreUsuario))
            {
                throw new AccesoDenegadoException("Solo se pueden cancelar las reservas propias");
            }

            bool estabaPendiente = reserva.EstaPendiente;
            bool estabaConfirmada = reserva.Estado == EstadoDeReserva.Confirmada;
            reserva.Cancelar();
            await _reservas.ActualizarEstadoAsync(
                reserva,
                Actividad.ReservaCancelada(reserva.NombreDelModelo()),
                await EventosDeCancelacionAsync(reserva, estabaConfirmada));
            if (estabaPendiente)
            {
                // La espera se corta recién con la cancelación guardada: si la base falla, la reserva
                // sigue Pendiente y su espera sigue viva para resolverla. Si la resolución ya había
                // arrancado, espera este candado y al entrar ve que la reserva dejó de estar pendiente.
                _resolutor.Cancelar(idReserva);
            }
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Solo el dueño puede pedir el comprobante, y solo existe si la reserva se aprobó alguna vez: una
    // cancelada después de aprobarse lo conserva. El archivo lo resuelve la capa de arriba.
    public async Task<DatosDeComprobante> ConsultarComprobanteAsync(Guid idReserva, Usuario solicitante)
    {
        await _candado.TomarAsync();
        try
        {
            Reserva reserva = await _reservas.BuscarAsync(idReserva)
                ?? throw new RecursoInexistenteException($"No existe la reserva {idReserva}");
            if (!reserva.FueHechaPor(solicitante.NombreUsuario))
            {
                throw new AccesoDenegadoException("Solo se puede descargar el comprobante de las reservas propias");
            }

            return reserva.TomarDatosDeComprobante()
                ?? throw new DominioException(
                    $"La reserva {idReserva} no tiene comprobante: solo las reservas aprobadas lo generan");
        }
        finally
        {
            _candado.Liberar();
        }
    }

    public Task<IReadOnlyList<LecturaDeReserva>> ConsultarReservasDeAsync(Usuario usuario)
        => ConsultarReservasDeAsync(usuario.NombreUsuario);

    // Los canales nuevos identifican al usuario por el nombre que trae su token, no por una sesión TCP.
    public async Task<IReadOnlyList<LecturaDeReserva>> ConsultarReservasDeAsync(string nombreUsuario)
    {
        await _candado.TomarAsync();
        try
        {
            return (await _reservas.ListarDeAsync(nombreUsuario?.Trim() ?? string.Empty))
                .Select(reserva => reserva.TomarLectura())
                .ToList();
        }
        finally
        {
            _candado.Liberar();
        }
    }

    public async Task<LecturaDeReserva> ConsultarReservaAsync(Guid idReserva)
    {
        await _candado.TomarAsync();
        try
        {
            return (await ObtenerAsync(idReserva)).TomarLectura();
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // SGP1: el servidor de pagos aparta la reserva antes de registrar el pago. Desde ese momento no
    // se puede cancelar ni pagar con otro pago hasta que este se resuelva (venta o LiberarPago).
    public async Task<LecturaDeReserva> ReservarParaPagoAsync(Guid idReserva, string nombreUsuario, Guid idPago)
    {
        await _candado.TomarAsync();
        try
        {
            Reserva reserva = await ObtenerAsync(idReserva);
            reserva.ReservarParaPago(idPago, nombreUsuario);
            await _reservas.ActualizarPagoEnCursoAsync(reserva);
            return reserva.TomarLectura();
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Pago rechazado: la reserva vuelve a poder pagarse o cancelarse. Un aviso repetido o de otro
    // pago no cambia nada y no escribe en la base.
    public async Task LiberarPagoAsync(Guid idReserva, Guid idPago)
    {
        await _candado.TomarAsync();
        try
        {
            Reserva reserva = await ObtenerAsync(idReserva);
            Guid? pagoAnterior = reserva.IdPagoEnCurso;
            reserva.LiberarPago(idPago);
            if (reserva.IdPagoEnCurso != pagoAnterior)
            {
                await _reservas.ActualizarPagoEnCursoAsync(reserva);
            }
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Cancelar una confirmada libera una unidad: además del aviso de la cancelación va la foto nueva
    // del modelo. Se cuenta antes de guardar, así que la reserva todavía figura entre las confirmadas.
    private async Task<IReadOnlyCollection<EventoDeIntegracion>> EventosDeCancelacionAsync(
        Reserva reserva, bool estabaConfirmada)
    {
        List<EventoDeIntegracion> eventos = new() { FabricaDeEventos.ReservaCancelada(reserva, estabaConfirmada) };
        if (estabaConfirmada && reserva.ModeloId is int idModelo
            && await _modelos.BuscarPorIdAsync(idModelo) is VehiculoModelo modelo)
        {
            eventos.Add(FabricaDeEventos.ModeloActualizado(
                modelo, await _reservas.ContarConfirmadasAsync(idModelo) - 1));
        }

        return eventos;
    }

    private async Task<Reserva> ObtenerAsync(Guid idReserva)
    {
        return await _reservas.BuscarAsync(idReserva)
            ?? throw new RecursoInexistenteException($"No existe la reserva {idReserva}");
    }

    private async Task ResolverReservaAsync(Guid idReserva)
    {
        DatosDeComprobante? comprobante = null;
        // Política de apagado: una resolución que todavía espera el candado se abandona (la reserva
        // queda Pendiente y el próximo arranque la reprograma). Una que ya lo tomó se completa, y el
        // cierre la espera junto con su comprobante.
        await _candado.TomarAsync(_apagado);
        try
        {
            Reserva? reserva = await _reservas.BuscarAsync(idReserva);
            // Si la cancelaron antes de que venciera el plazo, ya no hay nada que resolver.
            if (reserva is null || !reserva.EstaPendiente)
            {
                return;
            }

            VehiculoModelo modelo = await _modelos.BuscarPorIdAsync(reserva.ModeloId!.Value)
                ?? throw new InvalidOperationException(
                    $"La reserva pendiente {idReserva} apunta a un modelo que no existe");
            int confirmadas = await _reservas.ContarConfirmadasAsync(modelo.Id);
            if (modelo.Stock - confirmadas > 0)
            {
                reserva.Confirmar();
                // Solo una confirmación cuenta como compra en el historial. Un rechazo no registra nada
                // ni avisa a nadie: la disponibilidad no cambia.
                await _reservas.ActualizarEstadoAsync(
                    reserva,
                    Actividad.Compra(reserva.NombreDelModelo()),
                    new[]
                    {
                        FabricaDeEventos.ReservaConfirmada(reserva),
                        FabricaDeEventos.ModeloActualizado(modelo, confirmadas + 1)
                    });
                // DATETIME guarda segundos: la primera publicación usa el mismo snapshot que la recuperación.
                Reserva persistida = await _reservas.BuscarAsync(idReserva)
                    ?? throw new InvalidOperationException($"No existe la reserva aprobada {idReserva}");
                comprobante = persistida.TomarDatosDeComprobante();
            }
            else
            {
                reserva.Rechazar();
                await _reservas.ActualizarEstadoAsync(reserva, null);
            }
        }
        finally
        {
            _candado.Liberar();
        }

        if (comprobante is not null)
        {
            await GenerarComprobanteAsync(comprobante);
        }
    }

    // La aprobación y su actividad ya están confirmadas. Fallar el archivo no revierte SQL;
    // la información histórica queda guardada para el próximo intento de recuperación.
    private async Task GenerarComprobanteAsync(DatosDeComprobante comprobante, CancellationToken token = default)
    {
        try
        {
            await _comprobantes.GenerarAsync(comprobante, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception excepcion)
        {
            Console.Error.WriteLine(
                $"No se pudo generar el comprobante de la reserva {comprobante.IdReserva}; " +
                $"queda pendiente para recuperar al iniciar: {excepcion.Message}");
        }
    }
}
