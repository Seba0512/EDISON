# Documentación del Obligatorio 3 — capítulos en preparación

Borradores en Markdown de los capítulos del PDF de entrega (plan de trabajo, sección 6). Se unen en
un solo documento el sábado 21/11 a la noche y se exportan a PDF el domingo 22/11. Los números de
sección `x`/`y` se fijan al unir.

| Archivo | Capítulo | Dueño | Estado |
|---|---|---|---|
| `02-diseno-pagos-y-web.md` | 2. Diseño detallado: servidor de pagos, servidor web y cliente web | Juan | Listo para revisión |
| `04-decisiones-pagos-y-web.md` | 4. Decisiones: BFF, JWT *stateless*, 202 + `Channel`, regla de simulación, doble pago, webhook con reintentos, cola exclusiva de WEB, WebSocket | Juan | Listo para revisión |
| `07-configuracion-pagos-web-postman.md` | 7. Configuración de pagos y web, y colección de Postman | Juan | Listo para revisión |
| `10-errores-conocidos-y-mejoras.md` | 10. Errores conocidos y mejoras (toda la solución) | Juan | Listo para revisión |

Diagramas (fuente PlantUML e imagen exportada) en [`docs/uml/`](../uml/):

| Diagrama | Archivo |
|---|---|
| Clases del servidor de pagos | `clases-pagos.puml` / `.png` |
| Clases del servidor web y del cliente web | `clases-web.puml` / `.png` |
| Estados de un pago y de su notificación | `estados-pago.puml` / `.png` |
| Secuencia: registro, procesamiento y notificación de un pago | `secuencia-pago.puml` / `.png` |
| Secuencia: catálogo en tiempo real | `secuencia-catalogo-en-vivo.puml` / `.png` |

Para regenerar las imágenes con la imagen de Docker de PlantUML, desde `docs/uml`:

```powershell
docker run --rm -v "${PWD}:/data" -w /data plantuml/plantuml:1.2024.7 -tpng -charset UTF-8 clases-pagos.puml clases-web.puml estados-pago.puml secuencia-pago.puml secuencia-catalogo-en-vivo.puml
```
