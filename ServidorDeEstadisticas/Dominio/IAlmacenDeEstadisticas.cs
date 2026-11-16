namespace ServidorDeEstadisticas.Dominio;

// Persistencia de la proyección. Proyectar un evento es una sola unidad de trabajo: o se guardan el
// id del evento y sus cifras juntos, o no se guarda nada (Variaciones Protegidas: la proyección no
// sabe que abajo hay una transacción de MySQL).
internal interface IAlmacenDeEstadisticas
{
    Task<IProyeccionEnCurso> IniciarAsync(CancellationToken token);
}

// Una unidad de trabajo abierta. Si se descarta sin confirmar, no queda nada guardado.
internal interface IProyeccionEnCurso : IAsyncDisposable
{
    // false si el evento ya se había proyectado (reentrega o publicación repetida).
    Task<bool> RegistrarEventoAsync(Guid idEvento, CancellationToken token);

    // Las cifras actuales del modelo, bloqueadas hasta confirmar; nuevas si todavía no tiene.
    Task<EstadisticaDeModelo> ObtenerParaActualizarAsync(string modelo, CancellationToken token);

    Task GuardarAsync(EstadisticaDeModelo estadistica, CancellationToken token);

    // false si esa venta ya estaba registrada: una venta se cuenta una sola vez aunque llegue en
    // dos eventos distintos.
    Task<bool> AgregarVentaAsync(VentaProyectada venta, CancellationToken token);

    Task ConfirmarAsync(CancellationToken token);
}
