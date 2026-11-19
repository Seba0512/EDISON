namespace Servidor.Dominio.Eventos;

// Un evento listo para la outbox (§7.3): se guarda en la misma transacción que el cambio que lo
// produjo y el publicador lo manda a RabbitMQ después. El id viaja como MessageId: con él cada
// consumidor descarta las reentregas. El cuerpo ya está serializado en el formato del contrato.
public sealed record EventoDeIntegracion(Guid Id, string Ruta, byte[] Cuerpo, DateTime CreadoUtc);
