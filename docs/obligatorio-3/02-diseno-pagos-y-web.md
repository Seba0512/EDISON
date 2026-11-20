# 2. Diseño detallado por componente — Servidor de pagos, servidor web y cliente web

> Parte de Juan Ferreiro del capítulo 2. Se une con las secciones del servidor principal (Andrés)
> y de estadísticas, comprobantes y cliente administrativo (Sebastián).

Los dos servicios nuevos de esta parte siguen la misma organización en capas que el resto de la
solución. Las dependencias apuntan siempre hacia adentro: la API conoce los casos de uso, los casos
de uso conocen el dominio y las interfaces que lo rodean, y la infraestructura implementa esas
interfaces. Así el dominio no depende de MySQL, de gRPC ni de HTTP.

| Capa | Qué contiene | Ejemplo |
|---|---|---|
| `Api` | Adaptadores de entrada: controllers o endpoints, traducción de errores a `ProblemDetails` | `PagosController`, `SesionesEndpoints` |
| `Aplicacion` | Casos de uso que orquestan sin reglas propias, y las interfaces de lo que está afuera | `ServicioDePagos`, `IReservasRemotas` |
| `Dominio` | Entidades, objetos valor, reglas y excepciones (solo en SGP: el servidor web no tiene reglas de negocio) | `Pago`, `Tarjeta`, `IReglaDeAprobacion` |
| `Infraestructura` | MySQL, clientes gRPC y HTTP, RabbitMQ y servicios en segundo plano | `MysqlRepositorioDePagos`, `ConsumidorDeCatalogo` |
| `Program.cs` | Solo el armado (inyección de dependencias, autenticación, rutas) | — |

Los dos servicios usan el *Generic Host* de ASP.NET Core. Toda la concurrencia se resuelve con
`async`/`await`, `Task`, `Channel<T>` y `BackgroundService`; no se usa la clase `Thread`.

## 2.x Servidor de gestión de pagos (`ServidorDePagos`, SGP)

**Responsabilidad única:** registrar, procesar (simulado), consultar y notificar pagos. No sabe nada
de usuarios, catálogo ni navegadores. Expone una API REST en el puerto 8082 del host y tiene su
propia base `pagos`.

![Diagrama de clases del servidor de pagos](../uml/clases-pagos.png)

*Figura 2.x.1 — Clases principales del servidor de pagos, por capa.*

La figura muestra las cuatro capas. Los controllers solo llaman a dos casos de uso
(`ServicioDePagos` y `ServicioDeNotificaciones`). Estos dependen de interfaces (`IReservasRemotas`,
`IWebhookDelPrincipal`, `IRepositorioDePagos`, `IRepositorioDeNotificaciones`, `IReglaDeAprobacion`)
que la infraestructura implementa abajo. Los dos `BackgroundService` de infraestructura consumen las
colas en memoria que llena la API.

### Dominio

| Clase | Responsabilidad | Principio que la justifica |
|---|---|---|
| `Pago` | Un intento de pagar una reserva confirmada por su precio completo. Nace `Pendiente` con `Registrar(...)`, se resuelve **una sola vez** con `Resolver(regla)` y solo se puede notificar si está `Acreditado` (`ExigirQueSePuedaNotificar`). `FueHechoPor(usuario)` decide la autorización | Experto en información: el pago conoce su estado y su dueño, así que él decide qué se le puede hacer |
| `EstadoDePago` | `Pendiente`, `Acreditado`, `Rechazado`. Los dos últimos son finales | — |
| `Tarjeta` | Objeto valor. `Crear(numero)` acepta solo dígitos, entre 13 y 19, y **guarda únicamente los últimos 4**; el número completo se descarta | Objeto valor inmutable; seguridad por diseño (una filtración de la base no expone tarjetas) |
| `ReservaAPagar` | Lo que el servidor principal confirma al apartar la reserva: dueño, modelo e importe (el precio congelado al reservar, SP1). El comprador nunca elige el importe | — |
| `IReglaDeAprobacion` / `AprobacionPorTarjeta` | Decide si un pago se acredita. La simulación de SGP2: tarjeta terminada en `0000` → rechazado con motivo "Fondos insuficientes"; cualquier otra → acreditado | **Strategy**, Variaciones protegidas y OCP: una integración real con un medio de pago sería otra implementación, sin tocar `Pago` ni el procesador |
| `DominioException` y derivadas | `DatosInvalidosException` (400), `RecursoInexistenteException` (404), `AccesoDenegadoException` (403); la base se responde 409 | Mismo criterio que el servidor principal: la API traduce el tipo, no el mensaje |

Los estados del pago y de su aviso al servidor principal se resumen en la figura 2.x.2.

![Estados de un pago](../uml/estados-pago.png)

*Figura 2.x.2 — Estados de un pago y de su notificación.*

Un pago `Pendiente` pasa a `Acreditado` o `Rechazado` cuando lo procesa `ProcesadorDePagos`. Si el
servicio se reinicia antes, el pago sigue `Pendiente` en la base y se vuelve a encolar al arrancar.
Dentro de `Acreditado`, el aviso al servidor principal tiene su propio ciclo: queda pendiente en la
misma transacción que acredita el pago, se reintenta ante fallas transitorias y se puede volver a
disparar a mano.

### Aplicación

| Clase | Responsabilidad |
|---|---|
| `ServicioDePagos` | Controlador GRASP de los casos de uso del pago. `RegistrarAsync` valida lo local (tarjeta y URL del webhook de comprobante) **antes** de llamar a nadie, pide al servidor principal que aparte la reserva con el id del pago (`ReservarParaPagoAsync`), crea el `Pago` y lo guarda. Si el guardado falla, libera la reserva en el servidor principal para que no quede bloqueada por un pago inexistente. `ProcesarAsync` aplica la regla y, si el pago se rechazó, libera la reserva. `ConsultarAsync` y `ListarDeReservaAsync` verifican que el pago sea del usuario del token (403 si no) |
| `ServicioDeNotificaciones` | SGP4. Entrega los avisos vencidos, aplica el resultado (enviado, reintento con espera exponencial o descartado) y atiende el reenvío manual |
| `ColaDePagos` | `Channel<Guid>` sin límite y con un solo lector: desacopla el `202 Accepted` del procesamiento, que demora |
| `ColaDeNotificaciones` | `Channel<Guid>` para que un reenvío manual despierte al notificador enseguida, aunque la notificación automática esté apagada |
| `PoliticaDeReintentos` | Espera entre intentos: 2, 4, 8… segundos hasta un máximo de 60 |
| `IReservasRemotas` | Lo que el caso de uso necesita del servidor principal (apartar y liberar la reserva), sin saber que del otro lado hay gRPC (Indirección) |
| `IWebhookDelPrincipal` / `ResultadoDeEntrega` | El aviso de pago acreditado visto desde el caso de uso: no sabe de HTTP, firma ni cabeceras. El resultado dice si se entregó y si vale la pena reintentar |

### Infraestructura

| Clase | Responsabilidad |
|---|---|
| `ProcesadorDePagos` (`BackgroundService`) | Al arrancar vuelve a encolar los pagos `Pendiente`. Después lee la cola con `await foreach` y procesa **cada pago en su propia `Task`**, sin frenar la lectura. Guarda las tareas en un `ConcurrentDictionary` para esperarlas al apagar. Una falla técnica (servidor principal o base caídos) vuelve a encolar el pago; una regla incumplida lo descarta y lo loguea |
| `NotificadorDePagos` (`BackgroundService`) | Un único bucle: cada segundo entrega los avisos vencidos (solo si `PAGOS_NOTIFICAR=true`) y atiende al instante los reenvíos manuales (siempre). Al ser un solo bucle, nunca se envía el mismo aviso dos veces a la vez |
| `ReservasRemotas` | Cliente gRPC del servicio `Reservas` del servidor principal, con *deadline* de 5 s por llamada. Traduce los códigos gRPC con un diccionario: `InvalidArgument` → 400, `NotFound` → 404, `PermissionDenied` → 403, `FailedPrecondition` → 409, `Unavailable` y `DeadlineExceeded` → 503 |
| `WebhookDelPrincipal` | `POST /webhooks/pagos` al servidor principal con `X-Edison-Firma: sha256=<HMAC-SHA256 del cuerpo>`. La firma se calcula sobre los mismos bytes que se envían. Clasifica la respuesta: 2xx entregado; 408, 429, 5xx o sin conexión reintentable; 401 y 409 rechazo definitivo |
| `MysqlRepositorioDePagos` | Persistencia de los pagos. `GuardarResolucionAsync` actualiza el estado **solo si sigue `Pendiente`** y, si quedó acreditado, inserta el aviso en `notificaciones_pendientes` en la **misma transacción** |
| `MysqlRepositorioDeNotificaciones` | Avisos pendientes, en tandas de hasta 50 por vuelta |
| `FabricaDeConexionesMysql` / `EsperaDeLaBaseDeDatos` | Una conexión por operación (MySqlConnector mantiene un pool). El primer servicio del host espera a que MySQL responda (15 intentos cada 2 s) |

En la API, `FiltroDeExcepciones` traduce todas las excepciones a `ProblemDetails` en un solo lugar
(los controllers no tienen `try/catch`). Lo que no está en su tabla se responde 500 **sin detalles**
y se loguea, para no filtrar información interna.

### Base `pagos`

| Tabla | Para qué |
|---|---|
| `pagos` | Un pago por fila. Guarda solo `tarjeta_ultimos4`. La columna calculada `reserva_vigente` vale el id de la reserva mientras el pago está `Pendiente` o `Acreditado`, y `NULL` si se rechazó. Su `UNIQUE` impide que una reserva tenga dos pagos vigentes (segunda barrera contra el doble pago) |
| `notificaciones_pendientes` | Aviso de cada pago acreditado: intentos, próximo envío, cuándo se entregó y el último error |

El usuario de la base solo tiene `SELECT`, `INSERT`, `UPDATE` y `DELETE` sobre `pagos.*`: sin
permisos de DDL ni `DROP`.

### Colaboraciones: registro y procesamiento de un pago

![Secuencia de un pago](../uml/secuencia-pago.png)

*Figura 2.x.3 — Registro, procesamiento y notificación de un pago.*

La figura 2.x.3 sigue un pago desde el navegador:

1. El navegador envía `POST /api/pagos` al servidor web con su token. El servidor web valida el
   token y **reenvía el mismo cuerpo y el mismo `Authorization: Bearer`** al servidor de pagos.
2. SGP vuelve a validar el token y toma el usuario del claim `sub`, nunca del cuerpo.
3. `ServicioDePagos` valida la tarjeta y la URL del webhook. Si algo está mal, responde 400 sin
   llamar a nadie.
4. Llama por gRPC a `Reservas.ReservarParaPago` con un id de pago nuevo. El servidor principal
   verifica, bajo su candado, que la reserva sea del usuario, esté `Confirmada` y no tenga otro pago
   en curso, y devuelve el modelo y el precio congelado. Si no se cumple, SGP responde 403, 404 o 409
   y no guarda nada; si el servidor principal no responde, 503.
5. SGP guarda el pago `Pendiente`, lo encola y responde **202 Accepted** con
   `Location: /api/pagos/{id}`. El servidor web devuelve esa respuesta tal cual.
6. En segundo plano, `ProcesadorDePagos` espera `PAGOS_DEMORA_SEGUNDOS` y resuelve el pago. Un
   rechazo libera la reserva por gRPC (`LiberarPago`). Una acreditación deja el aviso pendiente en la
   misma transacción.
7. `NotificadorDePagos` envía el webhook firmado al servidor principal, que registra la venta. Si el
   servidor principal está caído, reintenta con espera exponencial hasta que vuelva.
8. Mientras haya pagos `Pendiente`, el navegador consulta `GET /api/pagos` cada 3 segundos.

## 2.y Servidor web de ventas (`ServidorWebDeVentas`, WEB) y cliente web

**Responsabilidad única:** ser el *backend for frontend* del navegador. Sirve los archivos del
cliente web, emite el JWT, consulta catálogo y reservas al servidor principal, reenvía los pagos al
servidor de pagos y empuja los cambios del catálogo por WebSocket. **No tiene reglas de negocio ni
base de datos propia.** Expone HTTP y WebSocket en el puerto 8081 del host.

![Diagrama de clases del servidor web](../uml/clases-web.png)

*Figura 2.y.1 — Clases principales del servidor web de ventas y su relación con el cliente web.*

En la figura 2.y.1, el cliente web (arriba) habla solo con los endpoints de la capa `Api`, por REST
y por WebSocket. Los endpoints delegan en `IPrincipalRemoto` (gRPC), `PagosRemotos` (HTTP hacia
SGP), `EmisorDeTokens` y `CentralDeCatalogo`. `ConsumidorDeCatalogo` hereda el esqueleto común de
consumidores de RabbitMQ del proyecto `Contratos` y alimenta a la central.

### Endpoints (capa `Api`)

| Clase | Rutas | Notas |
|---|---|---|
| `SesionesEndpoints` | `POST /api/sesiones` (201 con `{token, expiraEn}`), `DELETE /api/sesiones/actual` (204) | Las credenciales se validan contra el servidor principal por gRPC: son los mismos usuarios del OB1 y OB2, y el login queda en su historial. El `DELETE` no borra nada en el servidor (ver la decisión 4.y.2) |
| `CatalogoEndpoints` | `GET /api/modelos[?texto]`, `GET /api/modelos/{nombre}`, `GET /api/reservas[?estado]` | El catálogo es público; las reservas exigen token y siempre son las del usuario del token |
| `PagosEndpoints` | `POST /api/pagos`, `GET /api/pagos`, `GET /api/pagos/{id}` | Exigen token. Reenvían a SGP el cuerpo (hasta 16 KB) y el mismo `Authorization`, y devuelven el código, el tipo de contenido, la `Location` y el cuerpo tal cual |
| `CatalogoWebSocket` | `GET /ws/catalogo` con *upgrade* | Pública como el catálogo. Un pedido sin *upgrade* recibe 400. La conexión termina cuando el navegador cierra o cuando el servidor se apaga |
| `ClienteWeb` | `/` → `index.html`, archivos estáticos | Sirve `wwwroot` desde el mismo origen que la API, con `Content-Security-Policy` que solo permite recursos propios |
| `ManejadorDeErrores` | — | Traduce en un solo lugar los errores remotos a `ProblemDetails`: los códigos gRPC del principal (400, 401, 403, 404, 409, 503) y la caída o el *timeout* del servidor de pagos (503). Lo demás es 500 sin detalles |

### Aplicación e infraestructura

| Clase | Responsabilidad |
|---|---|
| `EmisorDeTokens` / `OpcionesJwt` | Firma el JWT con HS256: `sub` = usuario, emisor `edison`, audiencia `edison-web`, vigencia `JWT_MINUTOS` (60 por defecto). `OpcionesJwt` es una clase y no un `record` para que un `ToString` en un log no imprima la clave |
| `IPrincipalRemoto` / `PrincipalRemoto` | Clientes gRPC de `Autenticacion`, `Catalogo` y `Reservas` del servidor principal, con *deadline* de 5 s. Los endpoints no saben que del otro lado hay gRPC (Indirección) |
| `PagosRemotos` | `HttpClient` hacia SGP con *timeout* de 10 s y **sin seguir redirecciones**, para que el token del usuario no termine en otro host |
| `CentralDeCatalogo` | Registro de los navegadores conectados (`ConcurrentDictionary<Guid, ConexionWeb>`) y difusión de cada cambio a todos con `Task.WhenAll`. Una conexión que falla al enviar se da de baja |
| `ConexionWeb` | Envuelve un `WebSocket` con su propio `SemaphoreSlim(1,1)`: `SendAsync` no admite dos envíos simultáneos sobre el mismo socket, y dos eventos pueden llegar juntos |
| `CambiosDelCatalogo` | Traduce los eventos `modelo.actualizado` y `modelo.eliminado` al mensaje JSON que espera el navegador. Un diccionario por *routing key* (OCP): un evento nuevo es una entrada más |
| `ConsumidorDeCatalogo` (`BackgroundService`) | Declara una cola **exclusiva, auto-delete y con nombre generado** ligada a `modelo.*` y reenvía cada evento a la central. Hereda de `ConsumidorDeCola` (en `Contratos`) el ack manual, la cola de mensajes muertos y la reconexión a RabbitMQ |

### Cliente web (`wwwroot`)

Una sola página (`index.html`, `app.js` y `estilos.css`, unas 800 líneas en total) sin *framework*
ni recursos externos: funciona sin internet. Tiene cuatro secciones:

| Sección | Requisito | Cómo funciona |
|---|---|---|
| Ingreso y salida | CWP1 | `POST /api/sesiones`; el token se guarda en `sessionStorage` (no en `localStorage`, para que no sobreviva al cerrar la pestaña). Al vencer, la página cierra la sesión sola |
| Catálogo | CWP2, CWP3 | Tabla con nombre, precio y unidades disponibles. Se actualiza por WebSocket y la celda que cambia se resalta un segundo |
| Mis reservas confirmadas | CWP4 | `GET /api/reservas?estado=Confirmada`, cada una con un botón **Pagar** que pide la tarjeta y, opcionalmente, una URL de webhook para el comprobante. Se recarga cuando un cambio del catálogo puede ser una reserva propia recién confirmada |
| Mis pagos | CWP4 | `GET /api/pagos`, con refresco cada 3 s mientras haya alguno `Pendiente`. Cuando uno termina, recarga las reservas (la acreditada pasa a `Vendida`; la rechazada vuelve a poder pagarse) |

Todo lo que viene del servidor se escribe con `textContent` y nunca con `innerHTML`, para evitar
inyección de HTML (XSS).

### Colaboraciones: catálogo en tiempo real

![Secuencia del catálogo en vivo](../uml/secuencia-catalogo-en-vivo.png)

*Figura 2.y.2 — De RabbitMQ al navegador.*

La figura 2.y.2 muestra cómo un cambio llega a varios navegadores:

1. Al arrancar, `ConsumidorDeCatalogo` declara su cola exclusiva y la liga a `modelo.*` en el
   exchange `edison.eventos`.
2. Al abrir la página, el navegador **primero** abre el WebSocket y **después** pide la foto completa
   por `GET /api/modelos`. Los cambios que llegan mientras se carga la foto se guardan y se aplican al
   final; así no se pierde ninguno.
3. Cuando el servidor principal publica `modelo.actualizado` (alta o modificación del modelo, cambio
   de precio administrativo, reserva confirmada o cancelación de una confirmada), el consumidor lo traduce y la central lo envía a todos los
   navegadores a la vez, cada uno bajo su semáforo.
4. Si la conexión se corta, la página muestra "Reconectando…", reintenta a los 2 segundos y vuelve a
   pedir la foto completa.

### Pruebas automatizadas

`ServidorDePagos.Tests` cubre el dominio (`Pago`, `Tarjeta`), el caso de uso con dobles de prueba,
la traducción de errores gRPC, la clasificación de respuestas del webhook, las notificaciones y la
API con JWT. `ServidorWebDeVentas.Tests` cubre la traducción de eventos del catálogo, la difusión por
WebSocket, el cliente gRPC, la API y que el cliente web se sirva desde el mismo origen, con su
política de contenido y sin recursos externos.
