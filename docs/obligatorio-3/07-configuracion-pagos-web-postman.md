# 7. Configuración y ejecución — Servidor de pagos, servidor web y colección de Postman

> Parte de Juan Ferreiro del capítulo 7. La tabla general de variables, los comandos de Compose y
> los ejecutables de Windows los aporta Sebastián.

## 7.x Configuración del servidor de pagos y del servidor web

Toda la configuración llega por variables de entorno y se valida al arrancar: un valor inválido
detiene el servicio con un mensaje claro ("Configuración inválida: …") en lugar de fallar en el
primer pedido. Los secretos no tienen valor por defecto. En Docker los valores salen del `.env`
(copiado de `.env.example`) a través del `docker-compose.yml`.

### Servidor de gestión de pagos (`pagos`)

| Variable | Valor en Compose | Para qué |
|---|---|---|
| `MYSQL_CADENA_CONEXION` | `Server=mysql;…;Database=pagos;…` | Base propia `pagos` (se crea con `db/02-pagos.sql`) |
| `PRINCIPAL_GRPC_URL` | `http://servidor:5001` | gRPC `Reservas` del servidor principal (`ReservarParaPago`, `LiberarPago`) |
| `PRINCIPAL_WEBHOOK_URL` | `http://servidor:5002/webhooks/pagos` | Destino del aviso de pago acreditado |
| `WEBHOOK_SECRETO` | del `.env` (mínimo 16 caracteres) | Firma HMAC-SHA256 del aviso; tiene que ser igual en el servidor principal |
| `JWT_CLAVE` | del `.env` (mínimo 32 caracteres) | Valida el token que firma el servidor web; tiene que ser la misma |
| `JWT_EMISOR` / `JWT_AUDIENCIA` | `edison` / `edison-web` | Emisor y audiencia esperados en el token |
| `PAGOS_NOTIFICAR` | `true` | SGP4: `false` apaga el aviso automático; el reenvío manual sigue disponible |
| `PAGOS_DEMORA_SEGUNDOS` | `5` (de 0 a 300) | Demora simulada del procesamiento (SGP2) |
| `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS` | vacío | Lista blanca de hosts para la URL de webhook de comprobante que manda el comprador |

### Servidor web de ventas (`web`)

| Variable | Valor en Compose | Para qué |
|---|---|---|
| `PRINCIPAL_GRPC_URL` | `http://servidor:5001` | gRPC `Autenticacion`, `Catalogo` y `Reservas` |
| `PAGOS_URL` | `http://pagos:8080` | Servidor de pagos al que se reenvían los pagos |
| `JWT_CLAVE` | del `.env` (mínimo 32 caracteres) | Clave con la que firma el token |
| `JWT_EMISOR` / `JWT_AUDIENCIA` | `edison` / `edison-web` | Datos que van en el token |
| `JWT_MINUTOS` | `60` (de 1 a 1440) | Vigencia del token |
| `RABBITMQ_HOST`, `RABBITMQ_PUERTO`, `RABBITMQ_USUARIO`, `RABBITMQ_CLAVE` | `rabbitmq`, `5672` y los del `.env` | Conexión para recibir los eventos `modelo.*` |

### Puertos

| Servicio | Puerto en el host | Uso |
|---|---|---|
| Servidor web de ventas | `8081` (`WEB_PUERTO_HOST`) | Abrir **<http://localhost:8081>** en el navegador; API REST y `ws://localhost:8081/ws/catalogo` |
| Servidor de pagos | `8082` (`PAGOS_PUERTO_HOST`) | API REST de pagos, para Postman |
| Webhook del servidor principal | `5002` (`PRINCIPAL_WEBHOOK_PUERTO_HOST`) | Se publica solo para probar la firma desde Postman |

Fuera de Docker (ejecutables de Windows o `dotnet run`), si no se define `ASPNETCORE_HTTP_PORTS`
ni `ASPNETCORE_URLS`, el servidor web escucha en `http://localhost:8081` y el de pagos en
`http://localhost:8082`, los mismos puertos que publica Compose. Las URLs por defecto apuntan a
`localhost` (`5001`, `5002`, `8082` y RabbitMQ en `5672`), así que con MySQL, RabbitMQ y el
servidor principal en Docker alcanza con definir los secretos (`JWT_CLAVE`, `WEBHOOK_SECRETO`,
`RABBITMQ_CLAVE`) y, para el servidor de pagos, `MYSQL_CADENA_CONEXION` con la clave del `.env`.

### Probar el flujo desde el navegador

1. `docker compose up -d --build`.
2. Desde la consola (`Cliente`), crear un usuario, reservar un modelo y esperar
   `PLAZO_RESERVA_SEGUNDOS` a que se confirme.
3. Abrir <http://localhost:8081> e ingresar con ese usuario. La reserva aparece en
   **Mis reservas confirmadas**.
4. **Pagar** con una tarjeta de 13 a 19 dígitos. Terminada en `0000` se rechaza; cualquier otra se
   acredita a los `PAGOS_DEMORA_SEGUNDOS` segundos y la reserva pasa a `Vendida`.
5. Con el catálogo abierto en dos navegadores, cambiar un precio desde la consola o desde el
   cliente administrativo: cambia en los dos sin refrescar.

## 7.y Colección de Postman

Las APIs REST y el webhook se prueban con una colección de **Postman** (formato v2.1), guardada en
el repositorio:

| Archivo | Contenido |
|---|---|
| `postman/Edison-OB3.postman_collection.json` | 44 pedidos en tres carpetas, con el caso feliz y al menos un caso borde por endpoint, y pruebas automáticas en cada uno |
| `postman/Edison-OB3.postman_environment.json` | Environment *Edison OB3 - local (docker compose)*: URLs, usuarios, tarjetas de prueba y secreto del webhook |
| `postman/README.md` | Preparación y forma de correrla |

| Carpeta | Servidor | Qué cubre |
|---|---|---|
| 1. Servidor web de ventas | `{{urlWeb}}` (8081) | Sesiones JWT (CWP1): login, clave incorrecta, faltan datos, logout con y sin token. Catálogo (CWP2): listar, buscar, modelo inexistente (404). Reservas del usuario (CWP4): sin token y con token manipulado (401). Pagos (CWP4 → SGP): tarjeta rechazada y aprobada, pago concurrente de la misma reserva (409), tarjeta inválida y webhook con esquema no permitido (400), reserva inexistente (404), reserva o pago de otro usuario (403), reserva ya pagada (409) |
| 2. Servidor de pagos (directo) | `{{urlPagos}}` (8082) | Consulta de un pago y de los pagos de una reserva (SGP3), acceso ajeno (403), token firmado con otra clave (401), tarjeta con letras (400), reenvío de la notificación (SGP4) de un pago acreditado (202) y de uno rechazado (409) |
| 3. Webhook de pagos | `{{urlWebhookPrincipal}}` (5002) | Aviso firmado (SP3), aviso repetido con la misma venta (`nueva:false`), firma inválida, sin firma y cuerpo alterado después de firmar (401), evento desconocido, aviso sin `idPago`, reserva inexistente y otro pago para una reserva ya vendida, y verificación final de que la reserva quedó `Vendida` |

**Preparación.** Con todo levantado, crear desde la consola el usuario del environment (`usuario` /
`clave`), reservar un modelo y esperar a que quede **Confirmada**. Para los casos de recurso ajeno
se registra un segundo usuario (`usuarioAjeno` / `claveAjena`); si se deja vacío, esos casos se
saltean. `webhookSecreto` tiene que coincidir con `WEBHOOK_SECRETO` del `.env`, y
`PAGOS_DEMORA_SEGUNDOS` tiene que ser mayor que 0 para que el caso del pago concurrente encuentre el
primero todavía `Pendiente`.

**Ejecución.** Importar los dos archivos en Postman, elegir el environment y correr la colección
completa con el *Collection Runner*, en orden. Los pedidos guardan en el environment lo que usan los
siguientes (`token`, `idReserva`, `idPago`…), y los que consultan un pago se repiten solos mientras
siga `Pendiente`. Cada corrida completa paga y vende una reserva, así que para repetirla hace falta
otra reserva confirmada. También se puede correr por línea de comandos con
`npx newman run postman/Edison-OB3.postman_collection.json -e postman/Edison-OB3.postman_environment.json`.

La firma del webhook se calcula en el *pre-request script* de cada pedido de la carpeta 3:
`X-Edison-Firma: sha256=<hex de HMAC-SHA256(webhookSecreto, cuerpo crudo)>`. El WebSocket del
catálogo no entra en el *runner*; se puede abrir desde Postman con *New → WebSocket* en
`ws://localhost:8081/ws/catalogo`.
