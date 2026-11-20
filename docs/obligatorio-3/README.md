# Documentación del Obligatorio 3 — capítulos en preparación

Borradores en Markdown de los capítulos del PDF de entrega (plan de trabajo, sección 6). Se unen en
un solo documento el sábado 21/11 a la noche y se exportan a PDF el domingo 22/11. Los números de
sección `x`/`y` se fijan al unir.

| Archivo | Capítulo | Dueño | Estado |
|---|---|---|---|
| `00-portada.md` | 0. Portada, con el link al repositorio en la primera página | Andrés | Listo para revisión |
| `02-diseno-servidor-principal.md` | 2. Diseño detallado: servidor principal (dominio, canales gRPC y webhook, persistencia, arranque y cierre, datos de prueba) | Andrés | Listo para revisión |
| `02-diseno-pagos-y-web.md` | 2. Diseño detallado: servidor de pagos, servidor web y cliente web | Juan | Listo para revisión |
| `02-diseno-mensajeria-estadisticas-comprobantes.md` | 2. Diseño detallado: proyecto `Contratos` y topología de RabbitMQ, servidor de estadísticas, cliente administrativo y servidor de comprobantes | Sebastián | Listo para revisión |
| `04-decisiones-servidor-principal.md` | 4. Decisiones: Kestrel embebido, precio congelado, pago en curso, idempotencia de la venta, *outbox*, *publisher confirms*, errores por tipo, canal administrativo | Andrés | Listo para revisión |
| `04-decisiones-pagos-y-web.md` | 4. Decisiones: BFF, JWT *stateless*, 202 + `Channel`, regla de simulación, doble pago, webhook con reintentos, cola exclusiva de WEB, WebSocket | Juan | Listo para revisión |
| `04-decisiones-mensajeria-e-infraestructura.md` | 4. Decisiones: contratos compartidos, exchange *topic* y colas por servicio, ack manual e idempotencia, *dead-letter*, proyección de estadísticas, seguimiento en vivo, filtros, cola de trabajo de comprobantes, SC3, cliente administrativo, multi-stage y ejecutables | Sebastián | Listo para revisión |
| `05-docker-y-multi-stage.md` | 5. Docker: Dockerfiles, `docker-compose.yml`, medición single-stage contra multi-stage del servidor principal y escalado de comprobantes (SC2) | Sebastián | Listo para revisión |
| `07-configuracion-pagos-web-postman.md` | 7. Configuración de pagos y web, y colección de Postman | Juan | Listo para revisión |
| `07-configuracion-general-y-ejecucion.md` | 7. Variables del `.env`, comandos de Compose, pruebas y ejecutables de Windows del release | Sebastián | Listo para revisión |
| `08-supuestos.md` | 8. Supuestos (toda la solución) | Andrés | Listo para revisión |
| `09-cambios-sobre-requerimientos-anteriores.md` | 9. Cambios sobre requerimientos anteriores | Andrés | Listo para revisión |
| `10-errores-conocidos-y-mejoras.md` | 10. Errores conocidos y mejoras (toda la solución) | Juan | Listo para revisión |

Diagramas (fuente PlantUML e imagen exportada) en [`docs/uml/`](../uml/):

| Diagrama | Archivo |
|---|---|
| Clases del servidor principal (lo que agrega el OB3) | `clases-servidor-principal.puml` / `.png` |
| Estados de una reserva | `estados-reserva.puml` / `.png` |
| Secuencia: del aviso de pago a la venta y sus eventos | `secuencia-venta.puml` / `.png` |
| Clases del servidor de pagos | `clases-pagos.puml` / `.png` |
| Clases del servidor web y del cliente web | `clases-web.puml` / `.png` |
| Estados de un pago y de su notificación | `estados-pago.puml` / `.png` |
| Secuencia: registro, procesamiento y notificación de un pago | `secuencia-pago.puml` / `.png` |
| Secuencia: catálogo en tiempo real | `secuencia-catalogo-en-vivo.puml` / `.png` |
| Topología de RabbitMQ: exchange, colas y consumidores | `topologia-rabbitmq.puml` / `.png` |
| Clases del proyecto Contratos | `clases-contratos.puml` / `.png` |
| Clases del servidor de estadísticas | `clases-estadisticas.puml` / `.png` |
| Secuencia: estadísticas en vivo | `secuencia-estadisticas-en-vivo.puml` / `.png` |
| Clases del cliente administrativo | `clases-cliente-administrativo.puml` / `.png` |
| Clases del servidor de comprobantes | `clases-comprobantes.puml` / `.png` |
| Despliegue con Docker Compose | `despliegue-compose.puml` / `.png` |

Para regenerar las imágenes con la imagen de Docker de PlantUML, desde `docs/uml`:

```powershell
docker run --rm -v "${PWD}:/data" -w /data plantuml/plantuml:1.2024.7 -tpng -charset UTF-8 clases-servidor-principal.puml estados-reserva.puml secuencia-venta.puml clases-pagos.puml clases-web.puml estados-pago.puml secuencia-pago.puml secuencia-catalogo-en-vivo.puml topologia-rabbitmq.puml clases-contratos.puml clases-estadisticas.puml secuencia-estadisticas-en-vivo.puml clases-cliente-administrativo.puml clases-comprobantes.puml despliegue-compose.puml
```
