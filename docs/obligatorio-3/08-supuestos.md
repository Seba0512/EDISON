# 8. Supuestos

> Capítulo a cargo de Andrés Bustamante. Cubre toda la solución: Juan y Sebastián revisan los
> supuestos de sus componentes antes de unir el documento.

La letra deja abiertos varios puntos. Cada supuesto indica qué se asumió y por qué; donde afecta a
un requisito, se nombra.

## 8.1 Reservas, pagos y ventas

| # | Supuesto | Motivo |
|---|---|---|
| 8.1 | **Una reserva se paga con un único pago por su precio completo.** No hay pagos parciales ni en cuotas | La letra habla de "el pago" de una reserva. El importe lo fija el servidor principal (el precio reservado) y un aviso con otro importe no genera venta |
| 8.2 | **El precio se congela al pedir la reserva**, no al confirmarla | SP1 dice que la venta respeta el precio de la reserva. Congelarlo al pedirla cubre también un cambio de precio durante el plazo de resolución |
| 8.3 | **Una reserva puede tener un solo pago vigente a la vez.** Si el pago se rechaza, se puede volver a pagar con otro o cancelar | SGP1 pide pagar solo reservas sin pago acreditado. Un pago en proceso también bloquea, para que no se acrediten dos |
| 8.4 | **Una reserva con pago en curso o ya vendida no se puede cancelar.** No hay devoluciones | SP1. La letra no pide reembolsos |
| 8.5 | **Las reservas anteriores al Obligatorio 3 toman como precio reservado su precio aprobado**; las que no llegaron a aprobarse, el precio que tenía el modelo al migrar | Esas reservas no guardaban el precio de cuando se pidieron. Lo resuelve la migración 003 |
| 8.6 | **Una unidad vendida sigue ocupando stock.** El stock es la capacidad total del modelo | Si la venta liberara la unidad, se podría vender dos veces el mismo vehículo |
| 8.7 | **"Compra" y "venta" son cosas distintas.** En el historial, la compra sigue siendo la reserva confirmada (como en el OB1/OB2) y la venta es esa compra ya pagada | Mantiene el significado del historial anterior |
| 8.8 | **La fecha de la venta es la de acreditación del pago**, aunque el aviso llegue más tarde por reintentos | Es el momento en que ocurrió el hecho de negocio |
| 8.9 | **El pago es simulado y su resultado depende de la tarjeta:** terminada en `0000` se rechaza, cualquier otra se acredita | SGP2 pide simular. Una regla determinística permite mostrar los dos casos a pedido en la defensa |
| 8.10 | **La tarjeta solo se valida por formato** (13 a 19 dígitos) y se guardan los últimos 4 | No hay un medio de pago real detrás |

## 8.2 Canal web y usuarios

| # | Supuesto | Motivo |
|---|---|---|
| 8.11 | **Las reservas se siguen haciendo desde el cliente de consola.** La web permite ver el catálogo, pagar las reservas confirmadas y ver los pagos | CWP1 a CWP4 no piden reservar desde la web, y la letra exige mantener el cliente anterior |
| 8.12 | **El catálogo es público**; las reservas y los pagos exigen haber ingresado | Ver precios y disponibilidad no expone datos de nadie |
| 8.13 | **Los usuarios se registran desde la consola.** La web no tiene alta de usuarios | CWP1 pide usar los usuarios del OB1/OB2 |
| 8.14 | **El logout es del lado del cliente:** el navegador descarta el token | CWP1 pide login *stateless*; no hay sesiones que borrar en el servidor |
| 8.15 | **El catálogo web muestra también los modelos agotados**, con 0 disponibles | El comprador ve en vivo cuándo un modelo se agota o se repone |

## 8.3 Administración y estadísticas

| # | Supuesto | Motivo |
|---|---|---|
| 8.16 | **El administrador no es un usuario del sistema.** Se identifica con un secreto compartido (`ADMIN_TOKEN`) | La letra no define roles. Un token alcanza para el único cliente administrativo |
| 8.17 | **El cliente administrativo puede cambiar el precio de cualquier modelo**, también de uno agotado, y ese cambio no afecta a las reservas ya hechas | Idea de los docentes: cambiar precios del catálogo en tiempo real |
| 8.18 | **"Reservas confirmadas" en las estadísticas es un total histórico:** una cancelación posterior no lo resta, se cuenta aparte | SEC1 pide cuántas reservas se confirmaron, no cuántas siguen vigentes |
| 8.19 | **Los filtros opcionales de las estadísticas generales son:** fecha desde, fecha hasta, texto en el nombre del modelo y cantidad de puestos del ranking | CA2 deja los filtros a criterio del equipo |
| 8.20 | **Las estadísticas arrancan con el Obligatorio 3:** cuentan lo que ocurre desde que el servidor de estadísticas recibe eventos | No se reconstruye la historia anterior a los eventos |
| 8.21 | **Un modelo dado de baja conserva sus estadísticas** | Las ventas hechas no desaparecen |

## 8.4 Comprobantes

| # | Supuesto | Motivo |
|---|---|---|
| 8.22 | **Hay dos comprobantes distintos:** el de reserva aprobada (OB2, lo genera el servidor principal y se descarga desde la consola) y el de venta (OB3, lo genera el servidor de comprobantes) | SC1 pide un comprobante por venta y la letra pide mantener lo anterior |
| 8.23 | **El comprobante de venta es un archivo de texto** en una carpeta compartida por las instancias | La letra no pide un formato |
| 8.24 | **El webhook externo del comprobante (SC3) viene apagado**, y la URL la puede indicar el comprador al pagar | Es opcional y la demo corre sin internet |

## 8.5 Infraestructura

| # | Supuesto | Motivo |
|---|---|---|
| 8.25 | **Un contenedor MySQL con una base por servicio** (`edison`, `pagos`, `estadisticas`). Ningún servicio lee las tablas de otro | Mantiene la independencia entre servicios con una infraestructura simple para la demo |
| 8.26 | **Todo corre en una red de confianza, sin TLS.** El aviso de pago va firmado y el token web también | La demo es local; las limitaciones se declaran en el capítulo 10 |
| 8.27 | **Hay una sola instancia del servidor principal.** Comprobantes y el servidor web sí admiten varias | La letra solo pide escalar comprobantes (SC2) |
| 8.28 | **Un cierre inseguro del servidor principal conserva los datos** | Borrarlos, como en el OB2, dejaría a los demás servicios con datos huérfanos. Se puede volver al comportamiento anterior por configuración |
| 8.29 | **Los secretos se entregan por variables de entorno** desde un archivo `.env` que no se versiona; el repositorio trae `.env.example` con valores de demostración | Práctica habitual con Docker Compose |
