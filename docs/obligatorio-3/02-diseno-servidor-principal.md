# 2. Diseño detallado por componente — Servidor principal

> Parte de Andrés Bustamante del capítulo 2. Se une con las secciones de pagos y web (Juan) y de
> estadísticas, comprobantes y cliente administrativo (Sebastián).

## 2.z Servidor principal (`Servidor`, SP)

**Responsabilidad única:** ser el dueño de los usuarios, los modelos, las reservas y las ventas. Es el
mismo proceso del OB1 y OB2: sigue atendiendo al cliente de consola por el protocolo TCP propio, sin
cambios en ese protocolo. El Obligatorio 3 le agrega tres cosas:

1. **Dos canales de entrada nuevos**, servidos por un Kestrel embebido en el mismo proceso: gRPC
   (puerto 5001) para los otros servidores y el cliente administrativo, y un webhook HTTP (puerto
   5002) por el que el servidor de pagos avisa cada pago acreditado.
2. **La venta:** una reserva confirmada cuyo pago se acreditó pasa a `Vendida` y genera una `Venta`.
3. **La publicación de eventos** hacia RabbitMQ, con una *outbox* en su base.

![Diagrama de clases del servidor principal](../uml/clases-servidor-principal.png)

*Figura 2.z.1 — Clases del servidor principal que agrega o modifica el Obligatorio 3, por capa.*

La figura 2.z.1 se lee de izquierda a derecha. Los canales de entrada (TCP, gRPC y webhook) llaman a
los mismos servicios de dominio, que comparten un único `CandadoGlobal`. Los servicios trabajan con
las entidades y con interfaces de repositorio; las implementaciones MySQL guardan cada cambio junto
con sus eventos, y `PublicadorDeEventos` los lleva después a RabbitMQ. Las dependencias apuntan
siempre hacia el dominio: `Dominio` no referencia a gRPC, HTTP, MySQL ni RabbitMQ.

| Carpeta | Qué contiene | Cambios del OB3 |
|---|---|---|
| `Dominio/Entidades` | `Usuario`, `VehiculoModelo`, `Reserva`, `Venta`, `Actividad` | `Reserva` con precio congelado, pago en curso y estado `Vendida`; `Venta` nueva; `CambiarPrecioAdministrativo` en el modelo |
| `Dominio/Servicios` | Casos de uso bajo el candado global | `ServicioDeVentas` nuevo; `ReservarParaPagoAsync`, `LiberarPagoAsync`, `ListarCatalogoAsync` y `CambiarPrecioAdministrativoAsync` |
| `Dominio/Eventos` | `EventoDeIntegracion`, `FabricaDeEventos` | Nuevo |
| `Dominio/Repositorios` | Interfaces de persistencia (puertos) | `IRepositorioDeVentas` nuevo; los demás aceptan los eventos de cada cambio |
| `Dominio/Excepciones` | `DominioException` y derivadas | `RecursoInexistenteException`, `AccesoDenegadoException`, `CredencialesInvalidasException` |
| `Persistencia` | Repositorios MySQL | `MysqlRepositorioDeVentas`, `MysqlEventosSalientes`; las vendidas cuentan como stock ocupado |
| `Grpc` | Servicios gRPC e interceptores | Nuevo |
| `Http` | `ServidorHttp` (Kestrel) y `WebhookDePagos` | Nuevo |
| `Mensajeria` | `PublicadorDeEventos` | Nuevo |
| raíz | `Program`, `ServidorTcp`, `SesionDeCliente`, `Comandos` | `Program` arma y cierra también los canales nuevos |

Toda la concurrencia usa `async`/`await`, `Task`, `SemaphoreSlim` y `BackgroundService`. No se usa la
clase `Thread`.

### Dominio: la reserva y la venta

| Clase | Responsabilidad | Principio que la justifica |
|---|---|---|
| `Reserva` | Conoce su estado, su dueño, su precio y su pago en curso, y decide qué transición es válida. `PrecioReservado` se copia del modelo en el constructor y no tiene *setter*. `ReservarParaPago`, `LiberarPago` y `RegistrarVenta` son las tres operaciones nuevas | Experto en información: las reglas de SP1 y SGP1 viven en la entidad, no en los canales |
| `EstadoDeReserva` | `Pendiente`, `Confirmada`, `Rechazada`, `Cancelada` y el nuevo `Vendida` | — |
| `Venta` | Una reserva confirmada cuyo pago se acreditó. Se construye **a partir de la reserva** y rechaza un importe distinto de `PrecioReservado`. Guarda comprador, modelo, importe y fecha: no depende de que el modelo siga existiendo | Creador; la venta es inmutable |
| `VehiculoModelo` | El stock es la capacidad total; las disponibles se calculan restando las reservas `Confirmada` y `Vendida`. `CambiarPrecioAdministrativo` cambia solo el precio vigente | No hay contadores duplicados que se puedan desfasar |
| `FabricaDeEventos` | Único lugar que conoce los contratos de los mensajes. Los servicios deciden *cuándo* hay un evento; la fábrica sabe *qué forma* tiene | Fabricación pura y Variaciones protegidas: un cambio de contrato toca una clase |
| `DominioException` y derivadas | Una regla incumplida. Las derivadas le dicen a cada canal qué tipo de error es, sin mirar el mensaje | Los canales traducen el tipo: gRPC a un `StatusCode`, el webhook a un código HTTP y TCP a su estado de error |

Los estados de la reserva se resumen en la figura 2.z.2.

![Estados de una reserva](../uml/estados-reserva.png)

*Figura 2.z.2 — Estados de una reserva. `Vendida` y el subestado "con pago en curso" son del OB3.*

Una reserva nace `Pendiente` con el precio del modelo en ese momento. Al vencer
`PLAZO_RESERVA_SEGUNDOS` se confirma si queda stock o se rechaza si no. Una `Confirmada` puede
cancelarse mientras no tenga un pago en curso. Cuando el servidor de pagos registra un pago, la
reserva guarda su id (`IdPagoEnCurso`) y queda bloqueada: no se cancela ni acepta otro pago. Si el
pago se rechaza, se libera y vuelve a poder pagarse o cancelarse. Si se acredita, pasa a `Vendida`,
que es un estado final y sigue ocupando una unidad del stock.

### Servicios de dominio

| Clase | Responsabilidad |
|---|---|
| `CandadoGlobal` | Un `SemaphoreSlim(1,1)` compartido por todos los servicios. Una operación de dominio corre entera bajo el candado, llegue por TCP, por gRPC o por el webhook |
| `ServicioDeReservas` | Ciclo de vida de la reserva (OB1/OB2) más `ReservarParaPagoAsync` y `LiberarPagoAsync`. Al confirmar deja los eventos `reserva.confirmada` y `modelo.actualizado`; al cancelar, `reserva.cancelada` y, si estaba confirmada, la foto nueva del modelo |
| `ServicioDeVentas` | `RegistrarVentaAsync(PagoAcreditado)`: convierte la reserva en venta **una sola vez**. Si el pago ya generó una venta, la devuelve con `Nueva = false` |
| `ServicioDeModelos` | Alta, modificación y baja (OB1/OB2), que ahora dejan `modelo.actualizado` o `modelo.eliminado`. `ListarCatalogoAsync` incluye los modelos agotados para la web. `CambiarPrecioAdministrativoAsync` no exige ser el creador ni deja actividad en un historial, porque el administrador no es un usuario del sistema |
| `ServicioDeUsuarios` | Sin cambios de reglas. El login web reusa `IniciarSesionAsync`: mismos usuarios y mismo historial |

### Canales de entrada nuevos

`ServidorHttp` levanta Kestrel dentro del proceso, al lado de `ServidorTcp`. Escucha en dos puertos
con protocolos distintos: el 5001 solo HTTP/2 sin TLS (lo que necesita gRPC sin certificados) y el
5002 solo HTTP/1.1 para el webhook. Un filtro por puerto local hace que cada puerto atienda solo lo
suyo: el webhook no expone gRPC ni al revés. `ServidorHttp` no crea los servicios de dominio:
`Program` le registra como *singleton* las **mismas instancias** que usa el protocolo TCP, así los
tres canales comparten estado y candado.

| Servicio gRPC | Operaciones | Quién lo usa |
|---|---|---|
| `Autenticacion` | `Autenticar` | Servidor web (login) |
| `Catalogo` | `ListarModelos`, `ObtenerModelo` | Servidor web |
| `Reservas` | `ListarDeUsuario`, `ObtenerReserva`, `ReservarParaPago`, `LiberarPago` | Servidor web y servidor de pagos |
| `Administracion` | `CambiarPrecio` | Cliente administrativo |

Las clases gRPC solo traducen mensajes (`TraduccionGrpc`) y delegan en el servicio de dominio; no
tienen reglas ni `try/catch`. Dos interceptores resuelven lo transversal:

| Interceptor | Qué hace |
|---|---|
| `InterceptorDeErrores` | Rodea todos los servicios y traduce excepciones a códigos gRPC: `CredencialesInvalidasException` → `Unauthenticated`, `RecursoInexistenteException` → `NotFound`, `AccesoDenegadoException` → `PermissionDenied`, `DominioException` → `FailedPrecondition`, error de base → `Unavailable`. Cualquier otra cosa es `Internal` sin detalles y se registra en el log |
| `InterceptorDeAdministracion` | Solo sobre `Administracion`. Exige la metadata `x-admin-token` igual a `ADMIN_TOKEN`, comparando en tiempo constante. Si `ADMIN_TOKEN` está vacío el servicio queda deshabilitado, no abierto |

`WebhookDePagos` atiende `POST /webhooks/pagos`. Lee el cuerpo crudo (hasta 16 KB), verifica la
firma `X-Edison-Firma` (HMAC-SHA256 con `WEBHOOK_SECRETO`) **antes** de deserializar y recién
entonces llama a `ServicioDeVentas`. Sus respuestas son el contrato con el servidor de pagos:

| Respuesta | Cuándo | Qué hace el servidor de pagos |
|---|---|---|
| 200 `{ idVenta, nueva }` | Venta registrada (`nueva: true`) o aviso repetido (`nueva: false`) | Da el aviso por entregado |
| 401 | Firma ausente o inválida | No reintenta |
| 400 / 403 / 404 / 409 | Aviso mal formado, pago de otro usuario, reserva inexistente o regla incumplida | No reintenta |
| 413 | Cuerpo mayor al tope | No reintenta |
| 503 | La base no responde | Reintenta |

### Persistencia

| Tabla (base `edison`) | Cambio |
|---|---|
| `reservas` | Columnas `precio_reserva` (obligatoria) e `id_pago_en_curso`. El estado admite `Vendida` |
| `ventas` | Nueva. `UNIQUE(id_pago)` y `UNIQUE(id_reserva)` |
| `eventos_salientes` | Nueva (*outbox*): id, *routing key*, cuerpo JSON, creado, publicado e intentos |

La migración `db/migrations/003_ventas_y_eventos.sql` lleva una base del OB2 al esquema nuevo y es
repetible; `db/init.sql` crea el esquema completo en una instalación nueva. `ContarConfirmadasAsync`
y `ContarActivasAsync` cuentan también las vendidas, y la recuperación de comprobantes de reserva al
arrancar incluye las vendidas.

`MysqlRepositorioDeVentas.RegistrarAsync` hace en **una transacción** el `INSERT` de la venta, el
`UPDATE` de la reserva a `Vendida` (condicionado a que siga `Confirmada` con ese mismo pago), la
actividad del historial y el evento `venta.registrada`. Si el `INSERT` choca con una de las `UNIQUE`
devuelve `false` y no cambia nada.

### Colaboraciones: del aviso de pago a la venta y sus eventos

![Secuencia de la venta](../uml/secuencia-venta.png)

*Figura 2.z.3 — Registro de la venta y publicación de su evento.*

La figura 2.z.3 sigue el aviso de un pago acreditado:

1. El servidor de pagos envía el aviso firmado. `WebhookDePagos` verifica la firma sobre los bytes
   recibidos; si no coincide responde 401 y no interpreta el cuerpo.
2. `ServicioDeVentas` toma el candado global y busca una venta con ese `idPago`. Si existe, responde
   con la misma venta y `nueva: false`.
3. Si no existe, verifica que el pago sea del dueño de la reserva, crea la `Venta` (que valida el
   importe contra el precio reservado) y le pide a la reserva que se registre como vendida (que
   valida que esté confirmada y que ese sea su pago en curso).
4. El repositorio guarda venta, reserva, actividad y evento en una transacción.
5. `PublicadorDeEventos` encuentra el evento en la *outbox* (la revisa cada 500 ms), lo publica en
   el *exchange* `edison.eventos` y, cuando RabbitMQ lo confirma, lo marca como publicado.
6. RabbitMQ entrega `venta.registrada` a las colas de estadísticas y de comprobantes.

### Arranque y cierre

`Program.EjecutarAsync` arma todo a mano (inyección por constructor, sin contenedor para el
dominio) en este orden: configuración validada, espera de MySQL, repositorios, servicios, canales.
Antes de aceptar clientes resuelve un cierre inseguro anterior, ajusta las imágenes a la base,
recupera los comprobantes y reprograma las reservas pendientes.

El cierre (orden `salir`, Ctrl+C o `docker compose stop`) es ordenado: se cancela el token de
apagado, TCP y Kestrel dejan de aceptar pedidos **en paralelo** (hasta 10 s y 5 s) y después se
esperan hasta 3 s las reservas que se estaban resolviendo. El peor caso entra en los 20 s de gracia
que fija Compose. Los eventos que queden sin publicar siguen en la *outbox* y salen en el próximo
arranque. Un cierre inseguro conserva los datos, salvo que se pida lo contrario con
`BORRAR_DATOS_TRAS_CIERRE_INSEGURO=true`.

### Configuración propia

| Variable | Valor por defecto | Para qué |
|---|---|---|
| `SERVIDOR_PUERTO` | `8080` | Protocolo TCP del cliente de consola |
| `SERVIDOR_PUERTO_GRPC` | `5001` | gRPC (HTTP/2 sin TLS) |
| `SERVIDOR_PUERTO_WEBHOOK` | `5002` | Webhook de pagos |
| `RABBITMQ_HOST`, `RABBITMQ_PUERTO`, `RABBITMQ_USUARIO`, `RABBITMQ_CLAVE` | `localhost`, `5672`, `edison`; la clave es obligatoria | Broker de eventos. La clave no tiene valor por defecto |
| `WEBHOOK_SECRETO` | sin valor por defecto (obligatoria) | Verifica la firma del aviso de pago; igual a la del servidor de pagos |
| `ADMIN_TOKEN` | vacío (cambio de precio deshabilitado) | Protege el servicio gRPC `Administracion` |
| `BORRAR_DATOS_TRAS_CIERRE_INSEGURO` | `false` | `true` descarta los datos de la base `edison` tras un cierre inseguro |

Las variables del OB2 (`MYSQL_CADENA_CONEXION`, `PLAZO_RESERVA_SEGUNDOS`, directorios) no cambian.
Los tres puertos tienen que ser distintos: se valida al arrancar.

### Pruebas automatizadas

`Servidor.Tests` suma a las pruebas del OB2 cuatro grupos del OB3: las reglas de la reserva y la
venta (precio congelado, pago en curso que bloquea la cancelación, venta final que ocupa stock),
los servicios gRPC con sus códigos de error, los eventos que deja cada operación, y las ventas
(pago nuevo, pago repetido, reglas del aviso, carrera resuelta por la `UNIQUE` y cambio de precio
con y sin token). Se ejecutan con `dotnet run --project Servidor.Tests -c Release`.

### Datos de prueba

`db/datos-de-prueba.sql` carga 3 usuarios (`juan`, `ana` y `sofia`, clave `clave123`), 5 modelos y
8 reservas que cubren todos los estados, con sus 2 ventas, 3 pagos (2 acreditados y 1 rechazado) y
el historial de cada usuario. Los mismos hechos se cargan como eventos sin publicar en la *outbox*:
al arrancar, el servidor principal los publica y las estadísticas, los comprobantes de venta y el
catálogo web quedan al día por el camino normal, sin escribir en las bases de otros servicios. Se
cargan con `.\db\Cargar-Datos-De-Prueba.ps1 -Compose` seguido de `docker compose restart servidor`.
