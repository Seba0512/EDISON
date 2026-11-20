# 2. Diseño detallado por componente — Contratos, estadísticas, cliente administrativo y comprobantes

> Parte de Sebastián Luciardi del capítulo 2. Se une con las secciones del servidor principal
> (Andrés) y de pagos y web (Juan).

Esta parte cubre lo que conecta a los servicios entre sí (el proyecto `Contratos`) y los tres
componentes que viven de los eventos del servidor principal: el servidor de estadísticas, el cliente
administrativo que las muestra y el servidor de comprobantes de venta. Siguen la misma organización
que el resto de la solución: las dependencias apuntan hacia adentro, el dominio no conoce MySQL, gRPC
ni RabbitMQ, y `Program.cs` solo arma las piezas.

| Capa | Qué contiene | Ejemplo |
|---|---|---|
| Entrada | Adaptadores que reciben pedidos o mensajes: servicio gRPC, consumidor de RabbitMQ, opciones de consola | `EstadisticasGrpc`, `ConsumidorDeVentas`, `SeguimientoDeModelo` |
| `Aplicacion` | Casos de uso y las interfaces de lo que está afuera | `ProyeccionDeEventos`, `GeneracionDeComprobantes` |
| `Dominio` | Entidades y reglas | `EstadisticaDeModelo`, `ComprobanteDeVenta` |
| `Infraestructura` | MySQL, disco, HTTP y servicios en segundo plano | `MysqlAlmacenDeEstadisticas`, `ComprobantesDeVentaEnDisco` |

Toda la concurrencia usa `async`/`await`, `Task`, `Channel<T>` y `BackgroundService`. No se usa la
clase `Thread`.

## 2.s Contratos compartidos (`Contratos`)

**Responsabilidad:** ser la única definición de todo lo que cruza de un proceso a otro. Si dos
servicios tuvieran cada uno su copia del nombre de una cola o del formato de un evento, un cambio en
uno dejaría al otro sin mensajes sin que nada falle al compilar. Lo referencian todos los servidores
nuevos y el servidor principal.

![Clases del proyecto Contratos](../uml/clases-contratos.png)

*Figura 2.s.1 — Contenido del proyecto `Contratos`.*

| Parte | Qué define | Quién la usa |
|---|---|---|
| `Protos/edison_principal.proto` | Servicios gRPC del servidor principal: `Autenticacion`, `Catalogo`, `Reservas` y `Administracion` | SP (servidor), WEB, SGP y CA (clientes) |
| `Protos/estadisticas.proto` | Servicio `Estadisticas`: `ObtenerDeModelo`, `SeguirModelo` (*server streaming*), `ListarModelos` y `ObtenerGenerales` con filtros `optional` | SEC (servidor), CA (cliente) |
| `Eventos/EventosDeIntegracion.cs` | Nombres del exchange y de las *routing keys* (`RutasDeEventos`) y los cuerpos de los cinco eventos como `record` inmutables | SP (publica), SEC, SC y WEB (consumen) |
| `Mensajeria/Topologia` | Declara por código el exchange, las colas, sus *bindings* y la cola de muertos | Todos los que se conectan a RabbitMQ |
| `Mensajeria/FormatoDeEvento` | JSON camelCase y propiedades AMQP fijas: `MessageId` = id del evento, `Type` = routing key, mensaje persistente | SP al publicar, consumidores al leer |
| `Mensajeria/ConsumidorDeCola` | Esqueleto común de un consumidor (ver abajo) | SEC, SC y WEB |
| `Mensajeria/ConexionRabbit`, `OpcionesRabbit` | Conexión con reintentos cada 5 s hasta que el broker responda, y recuperación automática después | Todos |
| `Webhooks/FirmaDeWebhook` | Firma HMAC-SHA256 del aviso de pago (`X-Edison-Firma: sha256=<hex>`) y verificación en tiempo constante | SGP firma, SP verifica |
| `Webhooks/PoliticaDeUrlDeWebhook` | Qué URL de webhook de comprobante se acepta (SC3): `http`/`https`, absoluta, hasta 500 caracteres, sin credenciales y, si se define, solo los hosts de la lista blanca | SGP al registrar el pago, SC antes de enviar |

### La topología de RabbitMQ

![Topología de RabbitMQ](../uml/topologia-rabbitmq.png)

*Figura 2.s.2 — Exchange, colas y consumidores.*

El servidor principal publica todos los eventos en un único exchange `edison.eventos` de tipo
*topic* y durable. Cada servicio interesado tiene su cola, ligada solo a las *routing keys* que usa
(SP2: cada sistema recibe únicamente lo que le interesa):

| Cola | Tipo | Routing keys | Consumidor |
|---|---|---|---|
| `estadisticas.eventos` | Durable, nombre fijo, con *dead-letter* | `reserva.confirmada`, `reserva.cancelada`, `venta.registrada`, `modelo.*` | Servidor de estadísticas (una instancia) |
| `comprobantes.ventas` | Durable, nombre fijo, con *dead-letter* | `venta.registrada` | Servidor de comprobantes (N instancias que compiten) |
| `amq.gen-…` | Exclusiva, *auto-delete*, nombre generado | `modelo.*` | Cada instancia del servidor web (cola propia) |
| `edison.muertos` | Durable, ligada al exchange *fanout* `edison.dlx` | — | Nadie: se inspecciona desde el panel |

La topología la declaran **todos** al arrancar, el publicador y cada consumidor. Declarar es
idempotente, así que no importa quién arranque primero. Lo que importa es que la cola de un servicio
exista y guarde sus eventos aunque ese servicio nunca haya arrancado.

### El consumidor común (`ConsumidorDeCola`)

Es un *Template Method* sobre `BackgroundService`. Resuelve una vez lo que es igual para todos:
conectar con reintentos, declarar la topología, fijar el *prefetch*, consumir con **ack manual** y
decidir qué hacer con un error. Cada servicio solo indica qué cola consume (`Cola`) y cómo procesa
un evento (`ProcesarAsync`). Puede ajustar el *prefetch* (`MensajesSinConfirmar`), qué errores son
transitorios (`EsTransitorio`) y, en el caso del servidor web, cómo declarar su cola
(`DeclararColaAsync`).

| Qué pasa al procesar | Qué hace el consumidor |
|---|---|
| Se procesó bien | `BasicAck` **después** de procesar: si el proceso muere antes, RabbitMQ reentrega el mensaje |
| Error transitorio (base caída, *timeout*, disco con problemas) | Espera 5 s y lo devuelve a la cola (`nack` con `requeue`), sin descartarlo |
| Error permanente, primera vez | `nack` con `requeue`: se reintenta una vez |
| Error permanente, segunda vez (`Redelivered`) | `nack` sin `requeue`: va a `edison.muertos` y la cola sigue |
| El servicio se está apagando | No confirma: al cerrar el canal, RabbitMQ devuelve el mensaje a la cola |

Un mensaje sin `MessageId` válido o con un cuerpo que no corresponde al evento es **envenenado**:
reintentarlo no lo arregla, así que termina en la cola de muertos sin frenar a los demás.

`Contratos.Tests` cubre en 11 casos la firma del webhook, el formato de los eventos y la política de
URL. Con `--rabbit` suma 5 casos contra un RabbitMQ real: declarar dos veces es idempotente, cada
cola recibe solo sus eventos, un evento sin cola vuelve al publicador (`mandatory`), un rechazo sin
reencolar termina en `edison.muertos` y cada instancia web recibe todos los cambios con una cola que
se borra al cerrar.

## 2.t Servidor de estadísticas comerciales (`ServidorDeEstadisticas`, SEC)

**Responsabilidad única:** mantener las cifras comerciales por modelo (SEC1) y las generales
(SEC2), y entregarlas por gRPC, incluso en vivo (CA1). No lee las tablas del servidor principal:
arma sus cifras **proyectando los eventos** que recibe por la cola `estadisticas.eventos`, y las
guarda en su propia base `estadisticas`. Expone gRPC en el puerto 5003 (solo HTTP/2).

![Clases del servidor de estadísticas](../uml/clases-estadisticas.png)

*Figura 2.t.1 — Clases principales del servidor de estadísticas, por capa.*

### Dominio

| Clase | Responsabilidad | Principio que la justifica |
|---|---|---|
| `EstadisticaDeModelo` | Las cifras de un modelo: reservas confirmadas, reservas canceladas, ventas, total facturado, si está dado de baja y cuándo cambió. Cada evento se traduce en **una** operación suya (`AplicarConfirmacion`, `AplicarCancelacion`, `AplicarVenta`, `RegistrarActualizacion`, `RegistrarBaja`) y nadie más toca los contadores. La fecha de actualización nunca retrocede, aunque los eventos lleguen desordenados | Experto en información |
| `DatosDeEstadistica` | Foto inmutable de las cifras para guardarlas o exponerlas. `AvanzaSobre(otra)` dice si una foto es más nueva: las cifras solo crecen, así que es más nueva si alguna subió | Objeto valor |
| `VentaProyectada` | Una venta acreditada validada (id, modelo, importe positivo, fecha UTC) antes de tocar la base | — |
| `FiltroDeGenerales` | Los filtros opcionales de CA2: desde (incluido), hasta (excluido), texto en el nombre del modelo y largo del ranking (1 a 100, 5 por defecto). Se validan al crearlo, antes de consultar | Creador; fallar temprano |
| `IAlmacenDeEstadisticas` / `IProyeccionEnCurso` | La unidad de trabajo de una proyección: registrar el evento, leer el modelo para actualizarlo, agregar la venta, guardar y confirmar | Inversión de dependencias |
| `IConsultasDeEstadisticas` | Lecturas para gRPC: un modelo, la lista de modelos y las generales | Separar lecturas de escrituras |

Los supuestos de las cifras (confirmaciones históricas, canceladas aparte, solo factura una venta
acreditada, la baja conserva la historia) están en el capítulo 8 (8.18 a 8.21).

### Aplicación

| Clase | Responsabilidad |
|---|---|
| `ProyeccionDeEventos` | Traduce cada evento en cambios sobre las cifras de un modelo. En lugar de un `switch` tiene un diccionario *routing key → manejador*: sumar un evento es agregar una entrada (OCP). Es **idempotente**: el id del evento se registra en la misma transacción que sus cifras; si ya estaba, no cuenta nada y devuelve vacío |
| `CentralDeSuscripciones` | Reparte los cambios a quienes siguen un modelo en vivo. Cada suscriptor tiene **su propio `Channel`**, acotado a 10 avisos y descartando los más viejos (cada aviso es la foto completa). Un cliente lento no frena la proyección ni a los demás. `CerrarTodas` termina los *streams* al apagar el servidor |

### Entrada (gRPC) e infraestructura

| Clase | Responsabilidad |
|---|---|
| `EstadisticasGrpc` | Implementa `estadisticas.proto`. Solo traduce (`TraduccionGrpc`) y delega. En `SeguirModelo` primero se suscribe y después lee la cifra actual, así no se pierde un cambio que ocurra en el medio; los avisos que la foto ya incluía se descartan con `AvanzaSobre` |
| `InterceptorDeErrores` | Traduce excepciones en un solo lugar: dato inválido → `InvalidArgument`, base caída → `Unavailable`, el resto → `Internal` sin detalles internos. La cancelación del propio cliente no se trata como error |
| `ConsumidorDeEventos` | Hereda `ConsumidorDeCola`. Proyecta cada evento y, **después del commit**, publica las cifras en la central. Ignora con un aviso las *routing keys* de modelo que no proyecta. Usa *prefetch* 10: es una sola instancia y los mensajes se procesan de a uno, en orden |
| `MysqlAlmacenDeEstadisticas` | La unidad de trabajo en una transacción: `INSERT` en `eventos_procesados` (si choca con la clave, es una reentrega), `SELECT … FOR UPDATE` del modelo, `INSERT` de la venta y `UPDATE` de las cifras |
| `MysqlConsultasDeEstadisticas` | Lecturas. El texto del filtro se busca literal (`%` y `_` no son comodines) y los modelos dados de baja no se listan, pero conservan sus cifras |
| `EsperaDeLaBaseDeDatos` | Espera a MySQL antes de que arranque el consumidor |

### Base `estadisticas`

Se crea con `db/03-estadisticas.sql`, que también le da al usuario `edison` permisos sobre ella
(sin DDL).

| Tabla | Para qué |
|---|---|
| `modelos` | Cifras acumuladas por modelo. El nombre usa la misma intercalación que el servidor principal: no distingue mayúsculas |
| `ventas` | Detalle de cada venta acreditada (clave `id_venta`), con índices por fecha y modelo para las generales filtradas |
| `eventos_procesados` | Id de cada evento ya proyectado: la clave primaria es la barrera de idempotencia |

### Colaboraciones: estadísticas en vivo

![Secuencia de estadísticas en vivo](../uml/secuencia-estadisticas-en-vivo.png)

*Figura 2.t.2 — Del evento del servidor principal al cliente administrativo.*

1. El administrador elige un modelo y el cliente abre `SeguirModelo` (*server streaming*).
2. SEC registra el suscriptor, lee la cifra actual y la manda enseguida.
3. Cuando el servidor principal confirma una reserva o registra una venta, el evento llega a
   `estadisticas.eventos`.
4. El consumidor lo proyecta en una transacción. Si el id ya estaba, es una reentrega: no cuenta dos
   veces.
5. Después del commit, la central escribe las cifras nuevas en el `Channel` de cada suscriptor de
   ese modelo, y el método gRPC las reenvía por el *stream*. Solo entonces se confirma el mensaje.
6. Cuando el administrador corta con Enter, el token de la llamada se cancela, termina el
   `await foreach` y el suscriptor se da de baja (`Dispose`).

### Pruebas automatizadas

`ServidorDeEstadisticas.Tests` cubre en 23 casos las reglas de `EstadisticaDeModelo`, la proyección
de cada evento y su idempotencia, los mensajes envenenados, el seguimiento en vivo (cifra inicial,
filtro por modelo, baja al cortar, cierre al apagar, suscriptor lento), los filtros de las generales
y la traducción de errores. Con `--mysql "<cadena>"` suma 8 casos contra una base real: idempotencia
en la base, rollback de una proyección sin confirmar, mayúsculas, totales y ranking, período y texto
literal.

## 2.u Cliente administrativo (`ClienteAdministrativo`, CA)

**Responsabilidad:** la consola del administrador. Tiene tres opciones: seguir un modelo en vivo
(CA1), consultar las estadísticas generales con filtros opcionales (CA2) y cambiar el precio de un
modelo en el servidor principal. Es un cliente gRPC puro: no tiene base ni lógica de negocio.

![Clases del cliente administrativo](../uml/clases-cliente-administrativo.png)

*Figura 2.u.1 — Clases principales del cliente administrativo.*

| Clase | Responsabilidad |
|---|---|
| `Program` | Arma las piezas. Crea **un `GrpcChannel` por servidor** y lo reutiliza en todas las llamadas. Crear el canal no conecta, así que el cliente arranca aunque los servidores todavía no estén |
| `Menu` / `Opcion` | Muestra las opciones y ejecuta la elegida. Nunca cae por un error remoto: lo informa y vuelve al menú |
| `SeguimientoDeModelo` | CA1. Lista los modelos con estadísticas, abre el *stream* y muestra cada cifra. El corte con Enter lo espera una tarea (`Task.Run(Console.ReadLine)`) que cancela el token, sin `Thread` |
| `ConsultaDeGenerales` / `CriteriosDeGenerales` | CA2. Pide los cuatro filtros, todos opcionales (Enter los deja vacíos). Las fechas se ingresan como días locales y "hasta" incluye su día; se validan antes de llamar al servidor |
| `CambioDePrecioAdministrativo` | Muestra el catálogo y cambia el precio con `Administracion.CambiarPrecio`. Sin `ADMIN_TOKEN` configurado, la opción avisa y no llama |
| `EstadisticasRemotas`, `CatalogoAdministrado` | Indirección hacia los *stubs* generados: agregan el *deadline* de 5 s a las llamadas unarias (`PlazoDeLlamada`) y la metadata `x-admin-token` solo al cambio de precio |
| `ErroresRemotos` | Traduce cada `StatusCode` de gRPC a un mensaje claro para el administrador |
| `Vistas` | Lectura y escritura de consola (`LectorDeConsola`, `Presentadores`, `Consola`) |

`ClienteAdministrativo.Tests` (13 casos) cubre los filtros, la configuración, el *deadline*, que el
token viaje solo en el cambio de precio, la traducción de errores y el seguimiento con un servidor
de prueba (corte con Enter, *stream* cerrado por el servidor y servidor caído).

## 2.v Servidor de comprobantes de venta (`ServidorDeComprobantes`, SC)

**Responsabilidad única:** generar un comprobante por cada venta acreditada (SC1) y, si está
habilitado, avisar a un webhook externo (SC3, opcional). Es un *worker* sin puertos: solo consume
`comprobantes.ventas`. Se escala levantando más instancias, que compiten por la misma cola (SC2).

![Clases del servidor de comprobantes](../uml/clases-comprobantes.png)

*Figura 2.v.1 — Clases principales del servidor de comprobantes, por capa.*

| Clase | Responsabilidad | Principio que la justifica |
|---|---|---|
| `ConsumidorDeVentas` | Hereda `ConsumidorDeCola` con *prefetch* 1: una instancia ocupada no acapara ventas. Trata como transitorios los errores del disco (lleno, sin permisos), así la venta vuelve a la cola en lugar de perder su comprobante | *Competing consumers* |
| `GeneracionDeComprobantes` | Caso de uso de SC1. Si el comprobante ya existe, no lo regenera (una instancia pudo morir después de escribirlo y antes del ack). Si no, espera la demora simulada, lo guarda y, **solo si lo publicó esta instancia**, avisa al webhook | Controlador; idempotencia |
| `ComprobanteDeVenta` | Arma el texto con vehículo, comprador, importe, fecha local e instancia que lo generó ("Generado por"). El nombre del archivo sale **solo de la fecha UTC y del id de la venta**: dos instancias con la misma venta apuntan al mismo archivo. Rechaza ventas sin ids, comprador, vehículo o importe | Experto en información |
| `ComprobantesDeVentaEnDisco` | Escritura atómica en el volumen compartido: un temporal con nombre único y después `File.Move` **sin sobrescribir**. Nadie lee un comprobante a medio escribir y, si dos instancias llegan a la vez, solo una publica | Variaciones protegidas (`IComprobantesDeVenta`) |
| `NotificadorWebhook` | SC3. Elige el destino (la URL de la venta o la global), lo valida con `PoliticaDeUrlDeWebhook` y hace el `POST` con *timeout* de 5 s, **sin seguir redirecciones** y hasta 3 intentos solo ante errores que se arreglan esperando (sin respuesta, 408, 429, 5xx). Nunca lanza: el comprobante ya está generado | Fabricación pura |
| `SinNotificacion` | Lo que se usa con SC3 apagado (el valor por defecto): no hace ninguna llamada de red | *Null Object* |

El comprobante de venta es distinto del comprobante histórico de reserva que sigue generando el
servidor principal desde el OB2. Uno documenta una venta pagada; el otro, una reserva aprobada.

`ServidorDeComprobantes.Tests` (19 casos) cubre el contenido y el nombre del comprobante, la
reentrega sin regenerar, dos instancias con la misma venta (un solo comprobante), seis ventas entre
tres instancias (seis comprobantes) y SC3 contra un servidor HTTP local sin internet: lista blanca,
URL global, reintentos ante 5xx, sin reintento ante 4xx, redirecciones no seguidas, *timeout* y
webhook caído.

La prueba de escalado con Docker (`--scale comprobantes=3`, seis ventas y una instancia matada a
mitad) está en el capítulo 5.
