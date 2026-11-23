# Colección de Postman — Obligatorio 3

Prueba las APIs REST del Obligatorio 3 y el webhook de pagos, con el caso feliz y al menos un caso borde por endpoint:

| Carpeta | Servidor | Qué cubre |
|---|---|---|
| 1. Servidor web de ventas | `{{urlWeb}}` (8081) | Sesiones JWT (CWP1), catálogo (CWP2), reservas del usuario y pagos reenviados al servidor de pagos (CWP4) |
| 2. Servidor de pagos | `{{urlPagos}}` (8082) | Consulta de pagos y de los pagos de una reserva (SGP3), JWT de otra clave, reenvío manual de la notificación (SGP4) |
| 3. Webhook de pagos | `{{urlWebhookPrincipal}}` (5002) | Aviso `pago.acreditado` con firma HMAC válida e inválida, cuerpo alterado, aviso repetido (SP3: una notificación = una venta) |

Archivos:

- `Edison-OB3.postman_collection.json`: la colección (formato Postman v2.1).
- `Edison-OB3.postman_environment.json`: el environment para el `docker compose` local.

## Antes de correrla

1. Levantar todo: `docker compose up -d --build` (con el `.env` copiado de `.env.example`).
2. Desde la consola (`Cliente`), con el usuario del environment (`usuario` / `clave`):
   registrarse si hace falta, reservar un modelo y esperar `PLAZO_RESERVA_SEGUNDOS` a que la reserva quede **Confirmada**. Cada corrida completa paga y vende una reserva, así que para volver a correrla hace falta otra reserva confirmada.
3. Para los casos de recurso ajeno (403), registrar un segundo usuario (`usuarioAjeno` / `claveAjena`). Si `usuarioAjeno` queda vacío, esos casos se saltean.
4. `webhookSecreto` tiene que ser igual a `WEBHOOK_SECRETO` del `.env` (el valor por defecto es el de `.env.example`).
5. Dejar `PAGOS_DEMORA_SEGUNDOS` mayor a 0 (por defecto 5): el caso "pagar con un pago en curso" necesita que el primer pago siga Pendiente.

## Cómo correrla

- **Postman:** importar los dos archivos, elegir el environment *Edison OB3 - local (docker compose)* y ejecutar la colección completa con el *Collection Runner*, en orden. Los pedidos guardan en el environment lo que usan los siguientes (`token`, `idReserva`, `idPago`, …) y los que consultan un pago se repiten solos mientras siga Pendiente.
- **Línea de comandos (opcional):** `npx newman run postman/Edison-OB3.postman_collection.json -e postman/Edison-OB3.postman_environment.json`

Cada pedido también se puede mandar suelto después de una corrida, y su descripción explica qué espera.

## Notas

- La regla de simulación del servidor de pagos (SGP2): una tarjeta terminada en `0000` se rechaza y cualquier otra se acredita. La colección usa una de cada una.
- El aviso del webhook se firma en el *pre-request* de cada pedido: `X-Edison-Firma: sha256=<hex de HMAC-SHA256(webhookSecreto, cuerpo crudo)>`.
- El caso feliz del webhook devuelve `nueva: true` si llegó antes que el aviso automático del servidor de pagos (o con `PAGOS_NOTIFICAR=false`), y `nueva: false` si ese aviso ya había llegado. En los dos casos hay una sola venta.
- El catálogo en vivo (CWP3) va por WebSocket (`ws://localhost:8081/ws/catalogo`) y no entra en el runner. Se puede abrir desde Postman con *New → WebSocket*: cada cambio de precio o de stock llega como un mensaje JSON.
