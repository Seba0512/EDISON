# 9. Cambios sobre requerimientos anteriores

> Capítulo a cargo de Andrés Bustamante.

La letra pide conservar el cliente y los requisitos del OB1 y OB2. El protocolo TCP no cambió: los
mismos comandos, las mismas tramas y el mismo cliente de consola. Lo que sigue son los
comportamientos que el Obligatorio 3 obligó a modificar, cada uno con su motivo.

## 9.1 Cambios de comportamiento

| # | Antes (OB1/OB2) | Ahora (OB3) | Por qué |
|---|---|---|---|
| 1 | Una reserva tenía cuatro estados: `Pendiente`, `Confirmada`, `Rechazada` y `Cancelada` | Se agrega **`Vendida`**: una confirmada cuyo pago se acreditó. Es un estado final | SP1 |
| 2 | La reserva se aprobaba con el precio que tuviera el modelo al vencer el plazo | La reserva guarda el **precio de cuando se pidió** y se aprueba, se cobra y se vende a ese precio | SP1 |
| 3 | Una reserva confirmada se podía cancelar siempre | **No se puede cancelar** si tiene un pago en curso o si ya está vendida. El cliente recibe el error "La reserva tiene un pago asociado y no se puede cancelar" | SP1 |
| 4 | Las unidades disponibles eran el stock menos las reservas confirmadas | Se restan las **confirmadas y las vendidas**. Lo mismo vale para impedir la baja de un modelo o bajar su stock | Una unidad vendida no puede volver a ofrecerse |
| 5 | La "compra" del historial era el final del recorrido de una reserva | La compra sigue siendo la reserva confirmada. Se agrega una actividad nueva, **"Pagó su reserva de …"**, cuando se registra la venta | Distinguir compra (reserva aprobada) de venta (pago acreditado) sin cambiar el significado anterior |
| 6 | Solo el creador de un modelo podía cambiar su precio, y no si estaba agotado | Eso se mantiene en el cliente de consola. Además, el **cliente administrativo** puede cambiar el precio de cualquier modelo por gRPC | Canal administrativo del OB3 |
| 7 | Tras un cierre inseguro, el arranque siguiente **borraba** usuarios, modelos, reservas, historial, imágenes y comprobantes | Los datos **se conservan**. El borrado sigue disponible con `BORRAR_DATOS_TRAS_CIERRE_INSEGURO=true` | Las ventas, los pagos y las estadísticas viven en otras bases: borrar solo la del servidor principal las dejaría apuntando a reservas inexistentes |
| 8 | El comprobante de reserva se recuperaba al arrancar para las confirmadas y canceladas | También para las **vendidas** | Una vendida conserva su comprobante de reserva |
| 9 | Un modelo o una reserva inexistente y una regla incumplida eran el mismo tipo de error | Se distinguen **recurso inexistente**, **acceso denegado** y **credenciales inválidas**. En el cliente de consola el mensaje es el mismo de antes | Los canales nuevos necesitan responder 404, 403 y 401 |

## 9.2 Cómo lo ve el cliente de consola

El cliente no necesitó cambios en su conexión ni en su menú. Solo se nota en lo que muestra:

- En **Mis reservas** puede aparecer el estado `Vendida`. El estado viaja como texto, igual que los
  otros cuatro.
- El **comprobante de reserva** se puede descargar también de una reserva vendida.
- **Cancelar** una reserva con pago en curso o vendida devuelve un error claro.
- El **historial** suma la actividad del pago.
- Las **unidades disponibles** de un modelo ya no vuelven a subir cuando una reserva se vende.

## 9.3 Cambios en los datos

| Cambio | Detalle |
|---|---|
| Tabla `reservas` | Columnas nuevas `precio_reserva` (obligatoria) e `id_pago_en_curso` |
| Tabla `ventas` | Nueva, con `UNIQUE(id_pago)` y `UNIQUE(id_reserva)` |
| Tabla `eventos_salientes` | Nueva (*outbox* de eventos) |
| Bases `pagos` y `estadisticas` | Nuevas, una por servicio (`db/02-pagos.sql`, `db/03-estadisticas.sql`) |

Una instalación del OB2 se actualiza con `db/migrations/003_ventas_y_eventos.sql`, que completa el
precio reservado de las reservas existentes (supuesto 8.5). Las bases nuevas solo se crean solas
con un volumen de MySQL vacío; por eso la guía de ejecución indica `docker compose down -v` al pasar
de la entrega 2 a la 3.

## 9.4 Cambios en la configuración y el despliegue

| Antes | Ahora |
|---|---|
| El servidor escuchaba en un puerto (8080, TCP) | Escucha en tres: 8080 (TCP), 5001 (gRPC) y 5002 (webhook de pagos) |
| Arrancaba solo con MySQL | Necesita además `WEBHOOK_SECRETO` y `RABBITMQ_CLAVE`. Si RabbitMQ no está, arranca igual y publica los eventos cuando vuelve |
| Imagen Docker de una sola etapa | Imagen *multi-stage* (capítulo 5) |
| Compose con MySQL, servidor y cliente | Compose con MySQL, RabbitMQ y todos los servicios nuevos |

## 9.5 Lo que no cambió

- El protocolo TCP propio y su documentación (`docs/protocolo.md`), salvo el estado `Vendida` en la
  lista de estados posibles de una reserva.
- Registro y login de usuarios, alta, modificación, baja y búsqueda de modelos, transferencia de
  imágenes por partes, reserva con resolución diferida, cancelación de pendientes y confirmadas sin
  pago, comprobante de reserva e historial.
- El modelo asincrónico del OB2: `async`/`await`, `SemaphoreSlim` y `CancellationToken`, sin la
  clase `Thread`.

La regresión del OB1/OB2 se verifica con las pruebas automatizadas de `Servidor.Tests` (que
conservan todas las del OB2) y con el recorrido manual desde la consola del plan de pruebas.
