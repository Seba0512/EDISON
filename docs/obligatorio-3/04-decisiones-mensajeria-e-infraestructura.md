# 4. Decisiones de diseño e implementación — Mensajería, estadísticas, comprobantes e infraestructura

> Parte de Sebastián Luciardi del capítulo 4. Las decisiones del servidor principal (Andrés) y de
> pagos y canal web (Juan) van en sus secciones.

Cada decisión se presenta como **problema → alternativas → decisión → consecuencia**.

## 4.x.1 Un proyecto `Contratos` con todo lo que cruza entre procesos

- **Problema.** Seis procesos se hablan por gRPC, RabbitMQ y un webhook firmado. Si cada uno tiene
  su copia del nombre de una cola, del formato de un evento o de la firma, un cambio en uno deja al
  otro sin mensajes y nada falla al compilar.
- **Alternativas.** (a) Copiar las definiciones en cada servicio. (b) Un paquete NuGet aparte.
  (c) Un proyecto compartido de la solución.
- **Decisión.** (c). `Contratos` tiene los `.proto`, los `record` de los eventos con sus *routing
  keys*, la topología, el formato de los mensajes, el consumidor común, la firma del webhook y la
  política de URL. Los servicios lo referencian y los Dockerfiles lo copian en la etapa de *restore*.
- **Consecuencia.** Renombrar una cola o un campo es un cambio en un solo lugar y rompe la
  compilación de quien no lo acompañe. El costo es que cambiar un contrato obliga a recompilar a sus
  productores y consumidores, que es justamente lo que se quiere notar.

## 4.x.2 Un exchange *topic* y una cola durable por servicio interesado

- **Problema.** SP2 pide que los eventos no se pierdan si un servicio está caído y que cada uno
  reciba solo los que le interesan.
- **Alternativas.** (a) Avisar a cada servicio por REST: el servidor principal tendría que conocerlos
  y reintentar a cada uno. (b) Un exchange *fanout*: todos reciben todo y filtran. (c) Una cola por
  tipo de evento: un servicio interesado en cuatro eventos necesitaría cuatro colas y perdería el
  orden entre ellos. (d) Un exchange *topic* con una cola por servicio, ligada a sus *routing keys*.
- **Decisión.** (d). `edison.eventos` es *topic* y durable. `estadisticas.eventos` se liga a las
  reservas, las ventas y `modelo.*`; `comprobantes.ventas`, solo a `venta.registrada`. Las colas son
  durables, con nombre fijo, y los mensajes, persistentes.
- **Consecuencia.** El servidor principal publica sin saber quién escucha. Si estadísticas está
  apagado, sus eventos esperan en su cola y se procesan al volver; se probó con
  `docker compose stop estadisticas`, dos ventas y `start`. Sumar un consumidor es una cola y sus
  *bindings*, sin tocar al publicador. Que el evento salga aunque se caiga el servidor principal a
  mitad lo garantiza la *outbox* (capítulo 4 del servidor principal).

## 4.x.3 La topología la declaran todos, por código

- **Problema.** Si solo el publicador declarara las colas y un consumidor arrancara antes, el
  consumidor fallaría. Si solo las declarara el consumidor, los eventos publicados antes de que
  arranque por primera vez se perderían: no habría cola donde guardarlos.
- **Alternativas.** (a) Crearlas a mano en el panel. (b) Un archivo de definiciones cargado en el
  broker. (c) Que cada proceso declare la topología completa al conectarse.
- **Decisión.** (c), con `Topologia.DeclararAsync`, que es idempotente.
- **Consecuencia.** El orden de arranque no importa y un `docker compose down -v` deja todo
  funcionando sin pasos manuales. La definición vive en el código, versionada con el resto.

## 4.x.4 Ack manual después de procesar e idempotencia en cada consumidor

- **Problema.** Confirmar el mensaje al recibirlo pierde el evento si el proceso muere a mitad.
  Confirmarlo después de procesar puede hacer que se procese dos veces (el proceso muere después de
  hacer el trabajo y antes del ack). Además, la *outbox* puede publicar dos veces el mismo evento.
- **Alternativas.** (a) `autoAck`: como máximo una vez, con riesgo de pérdida. (b) Ack manual
  después de procesar, más consumidores idempotentes: al menos una vez, sin efectos duplicados.
- **Decisión.** (b). El `MessageId` de cada mensaje es el id del evento en la *outbox*. Estadísticas
  lo registra en `eventos_procesados` en la misma transacción que sus cifras. Comprobantes usa el id
  de la venta como nombre del archivo.
- **Consecuencia.** Ningún evento se pierde y ninguno se cuenta dos veces. La entrega es
  *at-least-once* (limitación 3 del capítulo 10), y los efectos son *exactly-once*.

## 4.x.5 Mensajes envenenados: un reintento y después a `edison.muertos`

- **Problema.** Un mensaje que falla siempre (cuerpo inválido, evento que no respeta el contrato)
  reencolado para siempre bloquea la cola: el consumidor lo recibe una y otra vez. Pero un error de
  la base caída sí se arregla esperando.
- **Alternativas.** (a) Descartarlo: se pierde sin rastro. (b) Reencolarlo siempre. (c) Distinguir
  errores transitorios de permanentes y mandar los permanentes a una cola de muertos.
- **Decisión.** (c). Lo transitorio (base caída, *timeout*, disco con problemas) se devuelve a la
  cola después de 5 s, sin límite. Lo permanente se reintenta una vez y, si vuelve a fallar
  (`Redelivered`), se rechaza sin reencolar. Las colas tienen `x-dead-letter-exchange = edison.dlx`,
  que lo deja en `edison.muertos`.
- **Consecuencia.** Un envenenado no frena a los demás y queda en el panel para inspeccionarlo. Una
  caída de MySQL no pierde eventos: esperan en la cola hasta que vuelva.

## 4.x.6 Estadísticas propias por proyección de eventos

- **Problema.** SEC necesita cifras por modelo y generales, en vivo.
- **Alternativas.** (a) Consultar por gRPC al servidor principal en cada pedido. (b) Leer las tablas
  del servidor principal. (c) Mantener una base propia que se actualiza con cada evento.
- **Decisión.** (c). SEC proyecta `reserva.confirmada`, `reserva.cancelada`, `venta.registrada` y
  `modelo.*` sobre su base `estadisticas`.
- **Consecuencia.** SEC responde aunque el servidor principal esté caído, y no le agrega carga.
  Ningún servicio lee las tablas de otro (supuesto 8.25), así que el esquema de cada base puede
  cambiar sin romper a los demás. El costo es la consistencia eventual: una cifra puede tardar lo que
  tarda el evento en llegar. Las estadísticas arrancan con el OB3 (supuesto 8.20).

## 4.x.7 Proyección sin `switch`: un manejador por *routing key*

- **Problema.** Cada evento modifica las cifras de forma distinta, y el contrato puede sumar
  eventos.
- **Alternativas.** (a) Un `switch` sobre la *routing key* en el consumidor. (b) Un diccionario
  *routing key → manejador* en `ProyeccionDeEventos`, con la regla de cada uno en
  `EstadisticaDeModelo`.
- **Decisión.** (b). El consumidor no conoce las reglas; la proyección elige el manejador y el
  dominio aplica el cambio.
- **Consecuencia.** Sumar un evento es una entrada del diccionario y un método del dominio (OCP).
  Una *routing key* de modelo que no se proyecta se ignora con un aviso, en lugar de mandarla a la
  cola de muertos: la cola recibe `modelo.*` y un evento de modelo nuevo no es un error.

## 4.x.8 Seguimiento en vivo con un `Channel` por suscriptor

- **Problema.** CA1 pide ver las cifras a medida que cambian. El consumidor de eventos no puede
  esperar a que cada cliente lea, y un cliente lento no puede atrasar a los demás.
- **Alternativas.** (a) Que el cliente consulte cada pocos segundos. (b) *Server streaming* de gRPC,
  con el consumidor escribiendo directo en cada *stream*. (c) *Server streaming* con un `Channel`
  acotado por suscriptor entre el consumidor y el *stream*.
- **Decisión.** (c). `CentralDeSuscripciones` da a cada suscriptor un `Channel` de 10 avisos que
  descarta los más viejos. El consumidor publica **después del commit**. `SeguirModelo` se suscribe
  antes de leer la cifra actual y descarta los avisos que esa foto ya incluía. La baja va en un
  `using`, así ocurre aunque el cliente corte o la escritura falle.
- **Consecuencia.** Nadie ve una cifra que la base podría deshacer y no se pierde un cambio entre la
  foto y la suscripción. Un cliente lento solo se pierde fotos intermedias, que no hacen falta porque
  cada aviso trae las cifras completas. Al apagar el servidor, los *streams* terminan normalmente.

## 4.x.9 Filtros de las estadísticas generales

- **Problema.** CA2 deja a criterio del equipo los filtros, que tienen que ser opcionales.
- **Decisión.** Cuatro filtros `optional` en el `.proto`: fecha desde, fecha hasta, texto en el
  nombre del modelo y largo del ranking (supuesto 8.19). En el servidor "desde" es inclusive y
  "hasta" exclusivo; el cliente pide días locales y convierte "hasta" en el día siguiente, así el día
  ingresado queda incluido. El texto se busca literal (`%` y `_` no son comodines) y el ranking va de
  1 a 100 puestos, 5 por defecto. Un rango invertido se rechaza en el cliente antes de llamar.
- **Consecuencia.** Sin filtros se obtiene el total histórico. Los totales cubren todo el conjunto
  filtrado y el ranking, solo los primeros puestos.

## 4.x.10 Comprobantes: cola de trabajo con consumidores competidores

- **Problema.** SC2 pide poder sumar instancias a mano y que el trabajo se reparta, porque generar
  un comprobante puede demorar.
- **Alternativas.** (a) Una cola por instancia: el publicador tendría que repartir. (b) Una sola
  cola compartida por todas las instancias, con *prefetch* 1.
- **Decisión.** (b). Todas consumen `comprobantes.ventas`. Con *prefetch* 1 cada una tiene a lo sumo
  un mensaje sin confirmar, así una instancia ocupada no acapara ventas. En Compose el servicio no
  tiene `container_name` ni `ports`, para poder escalarlo con `docker compose up -d --scale
  comprobantes=3`.
- **Consecuencia.** Se probó con 3 instancias y 6 ventas, matando una a mitad: las otras dos tomaron
  su mensaje y quedaron 6 comprobantes sin duplicados (capítulo 5). El orden entre ventas no se
  garantiza, y no hace falta.

## 4.x.11 Un comprobante por venta aunque haya reentregas o carreras

- **Problema.** Con ack después de procesar, una instancia puede morir con el archivo escrito y sin
  confirmar. La reentrega llega a otra instancia, que no debería generar otro comprobante ni dejar
  uno a medio escribir.
- **Alternativas.** (a) Registrar los comprobantes en una base. (b) Que el nombre del archivo sea la
  identidad de la venta y publicarlo de forma atómica.
- **Decisión.** (b). El nombre sale solo de la fecha UTC y del id de la venta (todas las instancias
  calculan el mismo, aunque corran en otra zona horaria). Se escribe un temporal con nombre único y
  se publica con `File.Move` sin sobrescribir. Si el archivo ya existe, no se regenera.
- **Consecuencia.** Nadie lee un comprobante a medio escribir, y si dos instancias llegan a la vez
  solo una lo publica. Las instancias comparten la carpeta (`./datos/comprobantes-venta`), sin base
  propia.

## 4.x.12 SC3 opcional, apagado por defecto y acotado

- **Problema.** SC3 pide avisar a una plataforma externa, pero la demo tiene que funcionar sin
  internet, y un servidor que hace `POST` a una URL que manda el usuario puede terminar llamando a
  servicios internos (SSRF).
- **Decisión.** `COMPROBANTES_WEBHOOK_HABILITADO=false` por defecto: con SC3 apagado se usa
  `SinNotificacion` (*Null Object*) y no hay ninguna llamada de red. Encendido, el destino es la URL
  que indicó el comprador o una global, validada con la misma `PoliticaDeUrlDeWebhook` que aplica el
  servidor de pagos al registrar el pago: `http`/`https`, absoluta, hasta 500 caracteres, sin
  credenciales y, si se define `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS`, solo esos hosts y sus
  subdominios. Cada intento tiene un *timeout* de 5 s, no se siguen redirecciones (una 3xx podría
  llevar el `POST` fuera de la lista) y se reintenta hasta 3 veces solo lo que se arregla esperando.
  Avisa únicamente la instancia que publicó el comprobante.
- **Consecuencia.** El comprobante nunca depende del webhook: si el destino está caído, igual queda
  generado. Una reentrega no manda dos avisos; si una instancia muere entre escribir y avisar, ese
  aviso se pierde, y se acepta porque la notificación es opcional. Con la lista vacía no se filtran
  hosts: quien encienda SC3 tiene que definirla (limitación 9 del capítulo 10).

## 4.x.13 Cliente administrativo: plazos acotados y corte sin `Thread`

- **Problema.** Un servidor colgado no puede trabar la consola, pero el seguimiento en vivo dura lo
  que quiera el administrador. Además, el corte se da con Enter y `Console.ReadLine` no tiene versión
  asincrónica.
- **Decisión.** Las llamadas unarias llevan un *deadline* de 5 s; el *stream* no, y se corta
  cancelando su token. La espera del Enter corre en `Task.Run(Console.ReadLine)` y cancela el token
  al volver. Siempre se espera ese Enter antes de volver al menú, aunque el *stream* termine antes:
  si no, la tarea pendiente se tragaría la siguiente opción. Hay un `GrpcChannel` por servidor,
  reutilizado.
- **Consecuencia.** La consola nunca queda colgada y un error remoto se informa sin cerrar el cliente.
  Se cumple la restricción de no usar `Thread`.

## 4.x.14 Imágenes multi-stage para todos los servicios

- **Problema.** La letra exige multi-stage para el servidor principal y justificarlo con números.
- **Alternativas.** (a) Multi-stage solo para el servidor principal. (b) El mismo esquema en todas
  las imágenes.
- **Decisión.** (b). Tres etapas en los siete Dockerfiles: `restore` (solo los `.csproj`), `build`
  (código y `dotnet publish`) y `final`. La imagen final es `aspnet:8.0` para los que usan Kestrel
  (servidor principal, pagos, web y estadísticas) y `runtime:8.0` para el *worker* de comprobantes y
  los dos clientes de consola.
- **Consecuencia.** Medido en el servidor principal: 327 MB contra 1.561 MB (−79 %), sin SDK ni
  código fuente en la imagen (capítulo 5). Cada servicio usa la imagen base más chica que le alcanza.

## 4.x.15 Ejecutables de Windows autocontenidos con una sola configuración

- **Problema.** La entrega pide las aplicaciones compiladas en Release con ejecutables para Windows
  y todo lo necesario para ejecutarlas. Fuera de Docker, cada aplicación lee variables de entorno y
  varios secretos tienen que coincidir entre aplicaciones.
- **Alternativas.** (a) Ejecutables que dependen del .NET instalado. (b) Autocontenidos, con un
  archivo de configuración por aplicación. (c) Autocontenidos, con un solo archivo y un lanzador.
- **Decisión.** (c). `publicar.ps1` publica los siete en Release para `win-x64`, autocontenidos, y
  arma el zip del release con `edison.env` (`CLAVE=valor` para todas, `Aplicacion.CLAVE=valor` para
  una), `Iniciar.ps1` y la guía `LEEME.md`.
- **Consecuencia.** La máquina no necesita .NET; solo Docker para MySQL y RabbitMQ. Cada secreto
  compartido aparece una sola vez, así no puede quedar distinto entre dos aplicaciones. El costo es
  el tamaño: 618 MB descomprimido y 274 MB el zip, que va al GitHub Release y no al zip de la
  entrega.
