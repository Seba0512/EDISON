# 4. Decisiones de diseño e implementación — Servidor principal

> Parte de Andrés Bustamante del capítulo 4. Las decisiones de pagos y del canal web (Juan) y de
> dead-letter, proyección e instancias de comprobantes (Sebastián) van en sus secciones.

Cada decisión se presenta como **problema → alternativas → decisión → consecuencia**.

## 4.z.1 Los canales nuevos van dentro del mismo proceso (Kestrel embebido)

- **Problema.** Los servidores nuevos necesitan consultar y modificar reservas, y el cliente de
  consola del OB1/OB2 tiene que seguir funcionando igual. Las reservas se protegen con un candado
  que vive en la memoria del servidor principal.
- **Alternativas.** (a) Un proceso aparte que exponga gRPC y lea la misma base. (b) Reemplazar el
  servidor TCP por ASP.NET Core. (c) Sumar Kestrel dentro del proceso actual.
- **Decisión.** (c). `ServidorHttp` levanta Kestrel al lado de `ServidorTcp`, y `Program` le
  registra las mismas instancias de los servicios de dominio.
- **Consecuencia.** TCP, gRPC y el webhook comparten estado y candado: una venta que llega por el
  webhook y una cancelación que llega por TCP no se pueden cruzar. Con (a) habría dos procesos
  escribiendo la misma reserva sin exclusión mutua. El protocolo TCP no cambió ni una trama. El
  costo es que el servidor principal sigue siendo una sola instancia (capítulo 10).

## 4.z.2 Un puerto por protocolo: gRPC en HTTP/2 y webhook en HTTP/1.1

- **Problema.** gRPC necesita HTTP/2. Sin TLS, Kestrel no puede negociar la versión en un mismo
  puerto, y el webhook lo llama un cliente HTTP/1.1.
- **Alternativas.** (a) Certificados y TLS para negociar por ALPN. (b) Un solo puerto con HTTP/2
  sin TLS y exigir HTTP/2 también al webhook. (c) Dos puertos.
- **Decisión.** (c). El 5001 atiende solo HTTP/2 y el 5002 solo HTTP/1.1. Un filtro mira el puerto
  local de la conexión y responde 404 si la ruta no corresponde a ese puerto.
- **Consecuencia.** No hacen falta certificados para la demo sin internet. Publicar el puerto del
  webhook para probar la firma con Postman no expone los servicios gRPC.

## 4.z.3 El precio se congela al reservar

- **Problema.** SP1 dice que la venta se hace al precio de la reserva, y el cliente administrativo
  cambia precios en cualquier momento.
- **Alternativas.** (a) Leer el precio del modelo al cobrar. (b) Congelarlo al confirmar. (c)
  Congelarlo al pedir la reserva.
- **Decisión.** (c). `Reserva` copia el precio en su constructor (`PrecioReservado`, columna
  `precio_reserva`) y no lo puede cambiar. `Confirmar()` ya no recibe un precio: aprueba con el
  reservado.
- **Consecuencia.** El comprador paga lo que vio al reservar aunque el precio cambie durante el
  plazo de resolución o después. El importe del pago no lo elige nadie: el servidor de pagos lo
  recibe del servidor principal y la `Venta` rechaza un aviso con otro importe. Las reservas
  anteriores a la migración toman su precio aprobado o, si no tenían, el del modelo (supuesto 8.5).

## 4.z.4 El pago en curso se guarda en la reserva

- **Problema.** SGP1: solo se paga una reserva confirmada y sin pago acreditado. SP1: una reserva
  con pago no se cancela. Dos pagos simultáneos, o un pago y una cancelación, pueden cruzarse.
- **Alternativas.** (a) Que el servidor de pagos consulte el estado y después registre (queda una
  ventana entre las dos cosas). (b) Que el servidor principal consulte al de pagos antes de
  cancelar. (c) Que la reserva guarde el id del pago que la está pagando.
- **Decisión.** (c). `ReservarParaPago(idPago, usuario)` corre bajo el candado: verifica dueño,
  estado y que no haya otro pago, y guarda `IdPagoEnCurso`. `Cancelar()` falla mientras exista.
  `LiberarPago(idPago)` lo borra si el pago se rechazó.
- **Consecuencia.** La exclusión la resuelve el dueño del dato en una sola operación atómica. Las
  dos operaciones son idempotentes: repetir `ReservarParaPago` con el mismo id no falla y liberar un
  pago que no es el vigente no hace nada, así el servidor de pagos puede reintentar una llamada cuya
  respuesta se perdió. El servidor principal nunca llama al de pagos: la dependencia va en un solo
  sentido.

## 4.z.5 Una notificación de pago genera una sola venta (idempotencia)

- **Problema.** SP3. El aviso llega *at-least-once*: el servidor de pagos reintenta ante un corte y
  además existe el reenvío manual. El mismo aviso puede llegar dos veces, incluso a la vez.
- **Alternativas.** (a) Confiar en que el emisor no repite. (b) Guardar los ids de los avisos
  procesados en una tabla aparte. (c) Usar el id del pago como clave natural de la venta.
- **Decisión.** (c), con dos barreras. En el código, `ServicioDeVentas` busca bajo el candado una
  venta con ese `idPago` y, si existe, la devuelve con `nueva: false`. En la base, la tabla `ventas`
  tiene `UNIQUE(id_pago)` y `UNIQUE(id_reserva)`; si el `INSERT` choca, la transacción se revierte y
  se devuelve la venta que ganó.
- **Consecuencia.** Repetir el aviso es inofensivo y responde 200, así el emisor deja de reintentar.
  La barrera de la base no depende del candado en memoria: seguiría valiendo con más de una
  instancia. `UNIQUE(id_reserva)` cubre además el caso de dos pagos distintos para la misma reserva:
  el segundo recibe 409. Se demuestra en la defensa con `PAGOS_NOTIFICAR=false` y el reenvío manual
  dos veces.

## 4.z.6 Venta, reserva, historial y evento en una sola transacción

- **Problema.** Registrar una venta toca cuatro cosas: la fila de la venta, el estado de la
  reserva, la actividad del comprador y el evento para los demás servicios. Un corte a mitad no
  puede dejar una venta sin reserva vendida ni una reserva vendida sin evento.
- **Decisión.** `MysqlRepositorioDeVentas.RegistrarAsync` hace los cuatro `INSERT`/`UPDATE` en una
  transacción. El `UPDATE` de la reserva lleva la condición `estado = 'Confirmada' AND
  id_pago_en_curso = @idPago`: si no afecta exactamente una fila, se revierte todo.
- **Consecuencia.** O queda todo o no queda nada. La condición del `UPDATE` repite en SQL lo que el
  dominio ya validó, como defensa si otra conexión cambió la reserva.

## 4.z.7 *Outbox*: los eventos se guardan con el cambio y se publican después

- **Problema.** SP2 pide que los eventos no se pierdan. Si el servidor guardara el cambio en MySQL
  y después publicara en RabbitMQ, un corte entre las dos cosas (o el broker caído) dejaría un
  cambio sin evento. Publicar primero y guardar después dejaría un evento de algo que no pasó.
  MySQL y RabbitMQ no comparten transacción.
- **Alternativas.** (a) Publicar directo después del `COMMIT` y reintentar en memoria. (b)
  Transacción distribuida. (c) *Transactional outbox*.
- **Decisión.** (c). Cada repositorio inserta sus eventos en `eventos_salientes` **dentro de la
  misma transacción** que el cambio. `PublicadorDeEventos`, un `BackgroundService`, lee los
  pendientes en orden de creación, los publica y los marca.
- **Consecuencia.** Si RabbitMQ está caído se puede seguir reservando y vendiendo: los eventos
  esperan en la base y salen cuando vuelve, también después de reiniciar el servidor. El costo es
  una demora de hasta 500 ms (el ritmo al que se revisa la tabla) y que la entrega pasa a ser
  *at-least-once*: si el proceso muere entre publicar y marcar, el evento sale otra vez.

## 4.z.8 Publicación confiable: *publisher confirms*, `mandatory` y mensajes persistentes

- **Problema.** `BasicPublish` devuelve el control antes de que el broker haya guardado el mensaje.
  Marcar el evento como publicado en ese momento podría perderlo.
- **Decisión.** El canal se abre con *publisher confirms* y seguimiento: `BasicPublishAsync` termina
  recién cuando el broker confirma, y lanza una excepción ante un rechazo. Se publica con
  `mandatory: true` (si el mensaje no llega a ninguna cola vuelve como error) y como persistente, a
  un *exchange* y colas durables. Solo después de la confirmación se marca la fila. Un evento
  rechazado suma un intento y queda pendiente. El publicador declara la topología completa al
  conectarse, así las colas de estadísticas y comprobantes existen aunque esos servicios nunca hayan
  arrancado.
- **Consecuencia.** Un evento marcado como publicado está guardado en disco por el broker y en al
  menos una cola. Si se cae la conexión, el publicador espera 5 s y vuelve a empezar con una
  conexión nueva.

## 4.z.9 El id del evento viaja como `MessageId`

- **Problema.** Con entrega *at-least-once*, los consumidores necesitan reconocer un evento
  repetido.
- **Decisión.** Cada `EventoDeIntegracion` nace con un `Guid` que es la clave de la fila en la
  *outbox* y viaja en la propiedad AMQP `MessageId`. Una republicación lleva el mismo id.
- **Consecuencia.** Estadísticas lo guarda en `eventos_procesados` y descarta el repetido;
  comprobantes no sobrescribe un archivo existente. La idempotencia de cada consumidor se explica en
  sus secciones.

## 4.z.10 `modelo.actualizado` lleva la foto completa, no la diferencia

- **Problema.** El catálogo web muestra precio y unidades disponibles en vivo (CWP3). Un evento del
  tipo "una unidad menos" deja el dato mal para siempre si se pierde o se repite.
- **Decisión.** `ModeloActualizado` lleva nombre, precio, stock total y disponibles. Lo emiten el
  alta y la modificación del modelo, el cambio de precio administrativo, la confirmación de una
  reserva y la cancelación de una confirmada.
- **Consecuencia.** Quien lo recibe reemplaza lo que tenía: aplicar dos veces el mismo evento da el
  mismo resultado. Un rechazo de reserva no emite nada porque la disponibilidad no cambia.

## 4.z.11 Los errores se traducen por tipo en un solo lugar

- **Problema.** Los servicios de dominio se usan ahora desde tres canales, y cada uno informa los
  errores a su manera. En el OB2 alcanzaba con el mensaje de `DominioException`.
- **Alternativas.** (a) `try/catch` en cada método gRPC. (b) Que el dominio conozca los códigos
  gRPC. (c) Excepciones de dominio con significado y un traductor por canal.
- **Decisión.** (c). `RecursoInexistenteException`, `AccesoDenegadoException` y
  `CredencialesInvalidasException` heredan de `DominioException`. `InterceptorDeErrores` las
  traduce a `NotFound`, `PermissionDenied`, `Unauthenticated` y `FailedPrecondition`; el webhook, a
  404, 403 y 409. Un error inesperado se registra y se responde sin detalles.
- **Consecuencia.** El dominio no sabe de gRPC ni de HTTP, los servicios gRPC no tienen manejo de
  errores y el cliente TCP no nota la diferencia, porque las excepciones nuevas siguen siendo una
  `DominioException`. El servidor de pagos y el servidor web convierten esos códigos en 404, 403,
  401 y 409.

## 4.z.12 El cambio de precio administrativo va por gRPC con un token

- **Problema.** El cliente administrativo cambia precios en tiempo real. En el protocolo TCP solo el
  creador de un modelo lo puede modificar, y el administrador no es un usuario del sistema.
- **Alternativas.** (a) Un comando nuevo en el protocolo TCP. (b) Un usuario administrador con
  permisos especiales. (c) Un servicio gRPC aparte protegido por un secreto compartido.
- **Decisión.** (c). `Administracion.CambiarPrecio` exige la metadata `x-admin-token`, que
  `InterceptorDeAdministracion` compara con `ADMIN_TOKEN` en tiempo constante. Con `ADMIN_TOKEN`
  vacío toda llamada se rechaza.
- **Consecuencia.** El protocolo del OB1/OB2 queda intacto y el cliente administrativo usa una sola
  tecnología (gRPC) para todo. El cambio pasa por la misma validación de precio que el alta, corre
  bajo el candado y emite `modelo.actualizado`, así se ve en la web sin refrescar. No toca las
  reservas hechas. No queda en el historial de ningún usuario, solo en el log.

## 4.z.13 Las vendidas siguen ocupando stock

- **Problema.** Las unidades disponibles se calculan como el stock menos las reservas confirmadas.
  Al pasar una reserva a `Vendida`, esa unidad no puede volver a ofrecerse.
- **Decisión.** `ContarConfirmadasAsync` y `ContarActivasAsync` cuentan `Confirmada` y `Vendida`, y
  `Reserva.EstaActiva` incluye a las vendidas.
- **Consecuencia.** Vender no cambia la disponibilidad (por eso la venta no emite
  `modelo.actualizado`), y un modelo con unidades vendidas no se puede dar de baja ni bajar su stock
  por debajo de ellas.

## 4.z.14 Un cierre inseguro ya no borra los datos por defecto

- **Problema.** En el OB2, arrancar después de un cierre inseguro descartaba los datos del servidor.
  Ahora las ventas, los pagos y las estadísticas viven en otras bases: borrar solo la del servidor
  principal dejaría pagos y cifras de reservas que ya no existen.
- **Decisión.** `BORRAR_DATOS_TRAS_CIERRE_INSEGURO` pasa a valer `false` por defecto. El arranque
  informa el cierre inseguro y conserva los datos.
- **Consecuencia.** Las bases de los distintos servicios no se desincronizan por matar un
  contenedor en la demo. El comportamiento del OB2 sigue disponible poniendo la variable en `true`.

## 4.z.15 Datos de prueba que pasan por la *outbox*

- **Problema.** Los datos de prueba tienen que verse en todos los servicios, y cada servicio tiene
  su base. Escribir a mano las cifras de estadísticas duplicaría su lógica y podría contradecirla.
- **Decisión.** El script carga las bases `edison` y `pagos` y deja los mismos hechos como eventos
  sin publicar en `eventos_salientes`.
- **Consecuencia.** Las estadísticas y los comprobantes de venta de los datos de prueba los generan
  los propios servicios al consumir los eventos. De paso, la carga demuestra que un evento guardado
  mientras el publicador no lo vio sale igual.
