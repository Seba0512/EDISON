# 10. Errores conocidos y posibles mejoras

> Capítulo a cargo de Juan Ferreiro. Cubre toda la solución. Si la corrida de casos borde o el
> ensayo de defensa encuentran un error que no se llegue a corregir antes de la entrega, se agrega
> en 10.1 con cómo reproducirlo.

## 10.1 Errores conocidos

Al cierre de esta entrega no hay errores conocidos sin corregir en los flujos que pide la letra
(pago → venta, catálogo en vivo, estadísticas en vivo, comprobantes con varias instancias y
regresión del OB1 y OB2 desde la consola). Lo que sigue son **limitaciones conocidas** del diseño:
comportamientos que se aceptaron a propósito para esta entrega y que conviene declarar.

## 10.2 Limitaciones conocidas

| # | Limitación | Por qué se aceptó | Cómo se mitiga hoy |
|---|---|---|---|
| 1 | **RabbitMQ es un punto único de falla.** Hay un solo nodo del broker | Un clúster excede el alcance de la demo | El servidor principal guarda cada evento en su outbox (`eventos_salientes`) en la misma transacción que el cambio y lo publica cuando el broker vuelve. Las colas y los mensajes son durables, y los consumidores se reconectan solos. Mientras el broker está caído se puede seguir vendiendo, pero el catálogo web deja de actualizarse en vivo y las estadísticas y los comprobantes se atrasan |
| 2 | **El logout no revoca el token.** Un JWT robado sirve hasta que vence | Es la contracara del login *stateless* que pide CWP1 (decisión 4.y.2) | Vigencia corta (`JWT_MINUTOS=60`), token en `sessionStorage` (se borra al cerrar la pestaña) y política de contenido que impide cargar scripts de otro origen |
| 3 | **La entrega es *at-least-once*.** El aviso de pago y los eventos de RabbitMQ pueden llegar más de una vez | Es lo que garantizan los reintentos y el ack manual; *exactly-once* entre servicios no existe sin coordinación costosa | Todos los receptores son idempotentes: el servidor principal con `UNIQUE(id_pago)` (`nueva:false`), estadísticas con `eventos_procesados`, comprobantes no sobrescribe un archivo existente y el catálogo web aplica el último valor |
| 4 | **El estado de los pagos en la web se consulta cada 3 segundos** mientras hay alguno `Pendiente` | El tiempo real que exige la letra es el del catálogo (decisión 4.y.11) | La consulta se corta apenas no quedan pagos pendientes |
| 5 | **Una sola instancia del servidor principal.** Su candado de reservas vive en memoria | Es el diseño del OB1 y OB2, y la letra no pide escalarlo | Los servicios nuevos no dependen de eso: el servidor web y comprobantes pueden tener varias instancias |
| 6 | **Un único contenedor MySQL** con una base por servicio | Simplicidad para la demo | Ningún servicio lee las tablas de otro, así que separarlos en servidores distintos solo cambia las cadenas de conexión |
| 7 | **Sin TLS.** El navegador, las APIs, gRPC y el webhook usan HTTP sin cifrar | Todo corre en la red interna de Docker o en `localhost`, y la demo es sin internet | El webhook va firmado con HMAC-SHA256 y el JWT tiene firma; el contenido no viaja cifrado |
| 8 | **La firma del webhook no incluye una marca de tiempo.** Un aviso capturado se podría reenviar | El receptor es idempotente: reenviar el aviso de un pago ya vendido responde `nueva:false` y no crea otra venta | `UNIQUE(id_pago)` en el servidor principal |
| 9 | **La lista blanca de URLs de webhook de comprobante viene vacía** en `.env.example` | El webhook externo (SC3) viene apagado (`COMPROBANTES_WEBHOOK_HABILITADO=false`) | Con la lista vacía solo se exige `http`/`https`, URL absoluta, hasta 500 caracteres y sin credenciales. **Quien prenda SC3 tiene que definir `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS`**; si no, la URL podría apuntar a un servicio interno (SSRF) |
| 10 | **Un aviso rechazado por el servidor principal (401 o 409) no se reintenta solo** | Reintentar daría el mismo resultado | Queda registrado con su error en `notificaciones_pendientes` y en el log, y se puede volver a disparar con `POST /api/pagos/{id}/notificaciones` |
| 11 | **Las claves de los usuarios usan SHA-256 con *salt*** (heredado del OB1/OB2) | Cambiarlo obliga a migrar todos los usuarios existentes | El *salt* evita tablas precalculadas, pero SHA-256 es rápido para un ataque de fuerza bruta |
| 12 | **El login no limita intentos fallidos** | No lo pide la letra | Cada intento queda en el historial del servidor principal |

## 10.3 Posibles mejoras

| Mejora | Qué resuelve |
|---|---|
| RabbitMQ en clúster con colas *quorum* | Limitación 1: el broker deja de ser un punto único de falla |
| Lista de tokens revocados (por `jti`) con vencimiento, o tokens de acceso cortos con *refresh token* | Limitación 2: cerrar sesión invalida el token de verdad |
| Empujar el cambio de estado del pago por el mismo WebSocket, en un canal por usuario autenticado | Limitación 4: la página no necesita consultar |
| Marca de tiempo dentro de la firma del webhook y rechazo de avisos viejos | Limitación 8: evita el *replay* aunque el receptor no fuera idempotente |
| TLS en el servidor web y en las APIs (o un proxy inverso con HTTPS), y `wss://` para el WebSocket | Limitación 7 |
| PBKDF2 (`Rfc2898DeriveBytes.Pbkdf2`) o Argon2 para las claves, con migración al próximo login | Limitación 11 |
| Límite de intentos de login por usuario y por dirección | Limitación 12: fuerza bruta |
| Alerta (o un endpoint de consulta) para los avisos de pago descartados | Limitación 10: que no dependan de leer el log |
| Lista blanca de hosts obligatoria cuando `COMPROBANTES_WEBHOOK_HABILITADO=true` | Limitación 9: el servicio no arrancaría con una configuración insegura |
| Comprobantes en PDF y guardados en un almacenamiento compartido | Hoy son archivos de texto en un volumen |

## 10.4 Si las ventas se quintuplicaran

- **Comprobantes:** ya escala horizontalmente con `docker compose up --scale comprobantes=N`; la
  cola reparte con `prefetch=1`.
- **Servidor web:** se pueden levantar varias instancias detrás de un balanceador. El login es
  *stateless* y cada instancia tiene su propia cola de catálogo, así que todas reciben todos los
  cambios.
- **Servidor de pagos:** el procesamiento ya es concurrente (una `Task` por pago). Para varias
  instancias, el estado vive en la base y la resolución solo se guarda si el pago sigue `Pendiente`,
  así que un pago no se resuelve dos veces; faltaría probarlo con carga y repartir los pendientes en
  lugar de que cada instancia los reencole todos al arrancar.
- **Servidor principal:** es el cuello de botella por su candado en memoria. Habría que mover la
  exclusión mutua a la base (por ejemplo `SELECT … FOR UPDATE` sobre la reserva) para poder tener
  más de una instancia.
- **Estadísticas:** la proyección es secuencial para mantener el orden; se podría particionar por
  modelo.
