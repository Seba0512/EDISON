# 4. Decisiones de diseño e implementación — Pagos y canal web

> Parte de Juan Ferreiro del capítulo 4. Las decisiones de outbox e idempotencia del servidor
> principal (Andrés) y de dead-letter, proyección e instancias de comprobantes (Sebastián) van en
> sus secciones.

Cada decisión se presenta como **problema → alternativas → decisión → consecuencia**.

## 4.y.1 Un servidor web de ventas aparte del servidor de pagos (BFF)

- **Problema.** El navegador necesita login, catálogo, reservas, pagos y tiempo real. La letra pide
  un servidor de gestión de pagos, pero no dice quién atiende al navegador.
- **Alternativas.** (a) Poner todo dentro de SGP. (b) Que el navegador hable directo con el servidor
  principal y con SGP. (c) Un *backend for frontend* (BFF) propio del canal web.
- **Decisión.** (c). `ServidorWebDeVentas` sirve el HTML, emite el JWT, consulta al servidor
  principal por gRPC, reenvía los pagos a SGP y empuja el catálogo por WebSocket. SGP queda como
  una API de pagos pura.
- **Consecuencia.** Cada servicio tiene una sola responsabilidad (alta cohesión). SGP se prueba
  entero desde Postman, sin navegador. Como el HTML, la API y el WebSocket salen del mismo origen,
  no hace falta configurar CORS. El navegador no puede hablar gRPC sin un proxy, así que (b) no era
  viable. El costo es un salto de red más en cada pago.

## 4.y.2 Login *stateless* con JWT compartido entre web y pagos

- **Problema.** CWP1 pide login y logout *stateless* con los mismos usuarios del OB1 y OB2, y SGP
  tiene que saber quién paga sin consultar a nadie.
- **Alternativas.** (a) Sesión en memoria del servidor con una cookie. (b) Un token opaco que SGP
  valide preguntando al servidor web. (c) JWT firmado.
- **Decisión.** (c). El servidor web valida usuario y clave contra el servidor principal por gRPC y
  firma un JWT con HS256 (`sub`, emisor `edison`, audiencia `edison-web`, 60 minutos por defecto).
  SGP valida **el mismo token** con la misma `JWT_CLAVE`. Los dos aceptan solo HS256, exigen el
  claim `sub` y usan `MapInboundClaims = false` para que `sub` no se renombre. El usuario sale
  siempre del token, nunca del cuerpo ni de un parámetro.
- **Consecuencia.** Ningún servidor guarda sesiones: el servidor web puede escalar a varias
  instancias sin compartir estado. El logout (`DELETE /api/sesiones/actual`) solo hace que el
  navegador descarte el token. **No hay revocación**: un token robado vale hasta que vence; por eso
  la vigencia es corta y el token vive en `sessionStorage`. Se declara como limitación en el
  capítulo 10.

## 4.y.3 Registro con `202 Accepted` y procesamiento en segundo plano

- **Problema.** SGP2 pide simular el procesamiento, que en la realidad demora. Si el pedido HTTP
  esperara el resultado, el navegador quedaría colgado y un corte perdería el pago.
- **Alternativas.** (a) Resolver dentro del pedido con `Task.Delay`. (b) Una tarea programada que
  revise la base cada tanto. (c) Productor/consumidor en memoria con `Channel<Guid>` y un
  `BackgroundService`.
- **Decisión.** (c). El registro guarda el pago `Pendiente`, lo escribe en `ColaDePagos` y responde
  **202** con `Location: /api/pagos/{id}`. `ProcesadorDePagos` lee la cola con `await foreach` y
  procesa cada pago en su propia `Task`, sin frenar la lectura. Al arrancar, vuelve a encolar todos
  los pagos que quedaron `Pendiente`.
- **Consecuencia.** El 202 dice la verdad: el pedido se aceptó y el resultado se consulta después.
  El `Channel` vive en memoria, pero nada se pierde porque la base es la fuente de verdad y se
  reencola al arrancar. Es el modelo asincrónico de .NET sin `Thread` ni *polling* de la base.

## 4.y.4 Regla de simulación determinística como *Strategy*

- **Problema.** SGP2 pide que el pago termine acreditado o rechazado, y en la defensa hay que poder
  mostrar los dos casos a pedido.
- **Alternativas.** (a) Resultado aleatorio. (b) Un monto máximo. (c) Según los últimos dígitos de
  la tarjeta.
- **Decisión.** (c), detrás de la interfaz `IReglaDeAprobacion`: una tarjeta terminada en `0000` se
  rechaza con motivo "Fondos insuficientes"; cualquier otra se acredita.
- **Consecuencia.** El resultado se elige al escribir el número, sin depender del azar. Cambiar la
  regla, o conectar un medio de pago real, es otra implementación de la interfaz: `Pago` y el
  procesador no cambian (OCP, Variaciones protegidas).

## 4.y.5 Doble barrera contra el doble pago

- **Problema.** SGP1 exige pagar solo reservas confirmadas sin pago acreditado. Dos pestañas pueden
  pagar la misma reserva al mismo tiempo.
- **Alternativas.** (a) Un candado dentro de SGP. (b) Consultar el estado al servidor principal y
  después guardar (deja una ventana entre la consulta y el guardado). (c) Que el dueño del dato
  aparte la reserva de forma atómica y, además, una restricción en la base propia.
- **Decisión.** (c). SGP genera el id del pago **antes** de llamar a `ReservarParaPago`. El servidor
  principal, bajo su candado, guarda ese id como pago en curso de la reserva y rechaza un segundo
  pago con `FailedPrecondition` (409). En la base `pagos`, la columna calculada `reserva_vigente`
  con `UNIQUE` impide dos pagos `Pendiente` o `Acreditado` de la misma reserva. Si el guardado falla
  después de apartar la reserva, SGP la libera para que no quede bloqueada.
- **Consecuencia.** La exclusión la resuelve quien es dueño del dato, sin coordinar candados entre
  servicios. Un candado en SGP no habría alcanzado: no protege si hubiera dos instancias.

## 4.y.6 Aviso al servidor principal: webhook firmado con reintentos

- **Problema.** SGP4 pide avisar cada pago acreditado. Si el servidor principal está caído, el aviso
  no se puede perder, y un reintento no puede generar dos ventas.
- **Alternativas.** (a) Publicar el aviso en RabbitMQ. (b) Llamar al webhook una vez, dentro del
  procesamiento. (c) Guardar el aviso con el pago y entregarlo con reintentos.
- **Decisión.** (c). Al acreditar, en la **misma transacción** se inserta una fila en
  `notificaciones_pendientes` (no puede quedar un pago acreditado sin aviso). `NotificadorDePagos`
  la entrega con `POST /webhooks/pagos`, firmada con HMAC-SHA256 sobre el cuerpo crudo
  (`X-Edison-Firma`). Ante 5xx, 408, 429 o falta de conexión reintenta a los 2, 4, 8… segundos hasta
  un máximo de 60. Ante 401 o 409 no insiste, porque daría lo mismo, y lo deja registrado. El cliente
  HTTP tiene *timeout* de 5 s y no sigue redirecciones, para que el aviso firmado no termine en otro
  lado.
- **Consecuencia.** La entrega es *at-least-once*: el mismo aviso puede llegar dos veces, y el
  servidor principal lo absorbe con `UNIQUE(id_pago)` respondiendo `nueva:false` (SP3). RabbitMQ
  también habría cumplido; se eligió el webhook porque es el patrón real de las pasarelas de pago y
  porque así la solución usa los cinco mecanismos que pide la letra.

## 4.y.7 Notificación desactivable y reenvío manual

- **Problema.** SGP4 pide que la notificación automática se pueda desactivar por configuración.
- **Alternativas.** (a) No crear el aviso cuando está apagada. (b) Crearlo siempre y solo dejar de
  entregarlo.
- **Decisión.** (b). Con `PAGOS_NOTIFICAR=false` el pago se acredita y el aviso queda pendiente sin
  enviarse. `POST /api/pagos/{id}/notificaciones` lo dispara a mano (también si ya se había enviado).
- **Consecuencia.** Prender la notificación más tarde entrega lo acumulado. El reenvío manual sirve
  para demostrar SP3 en la defensa: dispararlo dos veces genera una sola venta.

## 4.y.8 Una cola exclusiva por instancia del servidor web

- **Problema.** CWP3 pide ver precio y disponibilidad en tiempo real. Si hubiera varias instancias
  del servidor web, cada una tiene sus propios navegadores conectados.
- **Alternativas.** (a) Una cola durable compartida `web.catalogo`. (b) Una cola por instancia.
- **Decisión.** (b). Cada instancia declara una cola **sin nombre fijo, exclusiva y auto-delete**,
  ligada a `modelo.*`. No es durable a propósito.
- **Consecuencia.** Con una cola compartida, RabbitMQ repartiría los mensajes entre instancias y
  cada navegador vería solo parte de los cambios. Con una cola por instancia todas reciben todo
  (difusión). Si el servidor web está apagado no hay nadie mirando: la cola desaparece, no acumula
  mensajes viejos, y al volver el navegador pide la foto completa por REST. Es un ejemplo de que no
  todas las colas se configuran igual: la de comprobantes es durable y compartida (work queue).

## 4.y.9 WebSocket: semáforo por conexión y foto después de conectar

- **Problema.** `WebSocket.SendAsync` no admite dos envíos simultáneos sobre el mismo socket, y dos
  eventos pueden llegar juntos. Además, un cambio que llega mientras el navegador carga el catálogo
  se podría perder.
- **Alternativas.** (a) Un candado global para todas las conexiones. (b) Un `SemaphoreSlim(1,1)` por
  conexión. Para la carga: pedir la foto antes o después de abrir el WebSocket.
- **Decisión.** (b): cada `ConexionWeb` tiene su semáforo, y la central envía a todas a la vez con
  `Task.WhenAll`. El navegador abre **primero** el WebSocket, después pide la foto y aplica al final
  los cambios que llegaron mientras tanto.
- **Consecuencia.** Un navegador lento no demora a los demás, y los envíos sobre un mismo socket
  quedan en fila. No hay ventana en la que se pierda un cambio. Una conexión que falla al enviar se
  da de baja.

## 4.y.10 El servidor web reenvía el pago sin interpretarlo

- **Problema.** CWP4 pide pagar desde la web, pero las reglas de pago son de SGP.
- **Alternativas.** (a) Validar y armar el pedido en el servidor web. (b) Reenviar cuerpo y token.
- **Decisión.** (b). `PagosRemotos` reenvía el cuerpo (con un tope de 16 KB) y el mismo
  `Authorization: Bearer`, y devuelve el código, el cuerpo y la `Location` de SGP tal cual. Si SGP no
  responde, el servidor web contesta 503.
- **Consecuencia.** Las reglas viven en un solo lugar (DRY) y los errores de SGP (400, 403, 404, 409,
  503) llegan intactos al navegador. SGP vuelve a validar el token: no confía en el servidor web.

## 4.y.11 Estado de los pagos por consulta periódica acotada

- **Problema.** CWP4 pide ver el estado de los pagos, que cambia segundos después de registrarlos.
- **Alternativas.** (a) Empujar el cambio por WebSocket. (b) Consultar cada pocos segundos.
- **Decisión.** (b), acotado: la página consulta `GET /api/pagos` cada 3 segundos **solo mientras
  haya algún pago `Pendiente`**.
- **Consecuencia.** Es simple y la carga es mínima: deja de consultar apenas no hay pendientes. El
  tiempo real que exige la letra es el del catálogo, que sí va por WebSocket. Empujar también el
  estado del pago queda como mejora (capítulo 10).

## 4.y.12 Datos sensibles y URL del webhook de comprobante

- **Problema.** El comprador escribe un número de tarjeta y puede indicar una URL a la que, más
  tarde, un servidor le hará un POST (SC3).
- **Decisión.** De la tarjeta se guardan solo los últimos 4 dígitos. La URL se valida **al registrar
  el pago**, con la misma `PoliticaDeUrlDeWebhook` que vuelve a aplicar el servidor de comprobantes:
  absoluta, `http` o `https`, hasta 500 caracteres, sin usuario ni clave y, si
  `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS` está definida, solo esos hosts y sus subdominios.
- **Consecuencia.** Una filtración de la base no expone tarjetas. Con la lista de hosts definida, una
  URL hacia un servicio interno (por ejemplo `http://mysql:3306`) se rechaza con 400 antes de llegar
  a ningún servidor (SSRF). En el `.env.example` la lista viene vacía porque el webhook externo viene
  apagado (`COMPROBANTES_WEBHOOK_HABILITADO=false`); quien lo prenda tiene que definirla (capítulo 10).
