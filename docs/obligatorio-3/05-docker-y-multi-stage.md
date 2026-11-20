# 5. Docker y multi-stage

> Capítulo a cargo de Sebastián Luciardi.

Todas las aplicaciones que pueden correr en un contenedor tienen su Dockerfile, y RabbitMQ y MySQL
corren con sus imágenes oficiales (la letra exige que RabbitMQ esté en Docker). Un único
`docker-compose.yml` levanta toda la solución. Los comandos para usarlo están en el capítulo 7.

## 5.1 Los Dockerfiles

Los siete Dockerfiles siguen el mismo esquema de tres etapas. El contexto de build es la raíz del
repositorio, porque casi todos los servicios dependen de `Common` y de `Contratos`.

| Etapa | Imagen | Qué hace | Por qué así |
|---|---|---|---|
| `restore` | `sdk:8.0` | Copia **solo los `.csproj`** del servicio y de sus dependencias, y ejecuta `dotnet restore` | Esta capa queda en caché mientras no cambien las dependencias: cambiar un `.cs` no vuelve a bajar paquetes |
| `build` | la anterior | Copia el código y ejecuta `dotnet publish -c Release --no-restore` | Se rehace solo si cambió el código |
| `final` | `aspnet:8.0` o `runtime:8.0` | Copia únicamente lo publicado y define variables, puertos y `ENTRYPOINT` | Sin SDK, código fuente ni caché de NuGet |

| Dockerfile | Imagen final | Por qué esa imagen | Puertos que expone |
|---|---|---|---|
| `Servidor/Dockerfile` | `aspnet:8.0` | Kestrel embebido para gRPC y el webhook | 8080 (TCP propio), 5001 (gRPC), 5002 (webhook) |
| `ServidorDePagos/Dockerfile` | `aspnet:8.0` | API REST | 8080 |
| `ServidorWebDeVentas/Dockerfile` | `aspnet:8.0` | API REST, WebSocket y archivos estáticos del cliente web | 8080 |
| `ServidorDeEstadisticas/Dockerfile` | `aspnet:8.0` | gRPC | 5003 |
| `ServidorDeComprobantes/Dockerfile` | `runtime:8.0` | *Worker* que solo consume RabbitMQ; el `HttpClient` de SC3 es parte del runtime base | ninguno |
| `ClienteAdministrativo/Dockerfile` | `runtime:8.0` | Cliente de consola gRPC | ninguno |
| `Cliente/Dockerfile` | `runtime:8.0` | Cliente de consola del OB1/OB2 | ninguno |

`Servidor/Dockerfile.single-stage` no lo usa Compose: existe solo para repetir la medición de 5.3.

El `.dockerignore` es una **lista blanca**: excluye todo (`**`) y vuelve a incluir solo las
carpetas de los proyectos. Además excluye `bin`, `obj`, los datos locales, los `.env` y los propios
Dockerfiles. Así el contexto que se envía al motor es chico, no viaja ningún secreto ni dato local, y
editar un Dockerfile no invalida la capa del código fuente. La contracara es que un proyecto nuevo
hay que agregarlo a la lista: si no, su Dockerfile falla con "file not found".

## 5.2 El `docker-compose.yml`

![Despliegue con Docker Compose](../uml/despliegue-compose.png)

*Figura 5.1 — Contenedores, puertos publicados y volúmenes del proyecto `edison`.*

| Servicio | Imagen | Puertos publicados | Depende de |
|---|---|---|---|
| `mysql` | `mysql:8.4` | ninguno (solo red interna) | — |
| `rabbitmq` | `rabbitmq:3.13-management` | 5672 (AMQP), 15672 (panel) | — |
| `servidor` | `Servidor/Dockerfile` | 8080, 5001, 5002 | `mysql` sano, `rabbitmq` sano |
| `pagos` | `ServidorDePagos/Dockerfile` | 8082 → 8080 | `mysql` sano, `servidor` |
| `web` | `ServidorWebDeVentas/Dockerfile` | 8081 → 8080 | `rabbitmq` sano, `servidor` |
| `estadisticas` | `ServidorDeEstadisticas/Dockerfile` | 5003 | `mysql` sano, `rabbitmq` sano |
| `comprobantes` | `ServidorDeComprobantes/Dockerfile` | ninguno | `rabbitmq` sano |
| `cliente` | `Cliente/Dockerfile` | ninguno (perfil `cliente`) | `servidor` |
| `cliente-admin` | `ClienteAdministrativo/Dockerfile` | ninguno (perfil `cliente`) | `estadisticas`, `servidor` |

Decisiones del archivo:

- **Una sola instancia de MySQL con una base por servicio.** `db/init.sql`, `db/02-pagos.sql` y
  `db/03-estadisticas.sql` se montan en `/docker-entrypoint-initdb.d` y crean `edison`, `pagos` y
  `estadisticas` la primera vez que arranca el volumen. Los dos últimos le dan permisos al usuario
  `edison` sobre su base, porque la imagen de MySQL solo se los da sobre `MYSQL_DATABASE`.
- **El *healthcheck* de MySQL consulta tablas del OB3 de las tres bases**, no solo el puerto. Los
  servicios esperan con `depends_on: condition: service_healthy`, así ninguno arranca contra tablas
  que no existen. Un volumen creado con el esquema del OB2 nunca pasa a sano, y eso se nota enseguida
  en lugar de fallar con la primera venta.
- **RabbitMQ con nombre de nodo fijo** (`hostname: edison-rabbit`): el broker guarda colas y
  mensajes durables por nombre de nodo. Con el *hostname* aleatorio del contenedor, recrearlo
  perdería los mensajes que estaban esperando.
- **Volúmenes con nombre** para los datos de MySQL y RabbitMQ, y un *bind mount* (`./datos`, o lo
  que indique `EDISON_DATOS`) para las imágenes, los comprobantes de reserva, los comprobantes de
  venta y las descargas, para verlos desde la máquina.
- **`comprobantes` sin `container_name` ni `ports`**: así `--scale comprobantes=N` no choca por
  nombre ni por puerto (5.4).
- **Los clientes de consola en el perfil `cliente`**: no arrancan con `up`, porque necesitan una
  terminal interactiva. Se abren con `docker compose run --rm cliente` o `cliente-admin`, con
  `stdin_open` y `tty`.
- **Configuración por variables de entorno** tomadas del `.env`. Los secretos no tienen valor por
  defecto (`${VARIABLE:?mensaje}`): si falta uno, Compose no arranca y dice cuál. Lo común a los
  servicios que usan RabbitMQ va en un bloque reutilizable (`x-rabbit-env`).
- **`stop_grace_period` de 20 s** en los servicios .NET y de 30 s en MySQL, para que el cierre
  ordenado (confirmar o devolver los mensajes en curso, cerrar conexiones) llegue a terminar.
- **Zona horaria `America/Montevideo`** en los contenedores de la solución, para que las fechas que se ven
  coincidan con las de la máquina.

## 5.3 Por qué multi-stage: medición del servidor principal

La letra pide que el servidor principal use un build multi-stage y que se justifique con números
concretos por qué puede ser mejor que un single-stage. Para eso se construyeron dos imágenes del
mismo código y se midieron en la misma máquina.

### Las dos variantes

| | Single-stage (`Servidor/Dockerfile.single-stage`) | Multi-stage (`Servidor/Dockerfile`) |
|---|---|---|
| Imagen base final | `mcr.microsoft.com/dotnet/sdk:8.0` | `mcr.microsoft.com/dotnet/aspnet:8.0` |
| Etapas | Una: restaura, publica y ejecuta en la misma imagen | Tres: `restore` (solo los `.csproj`), `build` (código y `dotnet publish`) y `final` (solo el runtime y los binarios publicados) |
| Qué queda en la imagen | SDK, código fuente, caché de NuGet, `obj/` y los binarios | Runtime de ASP.NET Core y los binarios publicados |

Las dos copian primero los `.csproj` y hacen `dotnet restore` antes de copiar el código. Así la
comparación aísla el efecto de las etapas: la única diferencia es con qué se queda la imagen final.
El single-stage es el Dockerfile del OB2 con `Contratos` y los puertos nuevos. No lo usa Compose:
existe solo para poder repetir la medición.

### Resultados

Medido el 20/11/2026 en Windows 11 con Docker Desktop (motor 29.9.3, BuildKit), SDK 8.0.427 y
runtime de ASP.NET Core 8.0.34. Las imágenes base ya estaban descargadas, así que los tiempos no
incluyen bajarlas.

| Métrica | Single-stage | Multi-stage | Diferencia | Cómo se midió |
|---|---|---|---|---|
| Tamaño de la imagen en disco | 1.561 MB | 327 MB | **−79 %** | `docker image inspect --format '{{.Size}}'` |
| Tamaño para transferir (comprimida) | 461 MB | 93 MB | **−80 %** | `docker save <imagen> \| gzip -1 \| wc -c` |
| Capas del sistema de archivos | 21 | 8 | −13 capas | `docker image inspect --format '{{len .RootFS.Layers}}'` |
| Pasos en el historial | 28 | 14 | −14 pasos | `docker history -q <imagen> \| wc -l` |
| SDK de .NET dentro de la imagen | sí (1 SDK) | no | | `docker run --rm --entrypoint sh <imagen> -c 'dotnet --list-sdks'` |
| Código fuente dentro de la imagen | sí (67 archivos `.cs` en `/src`) | no (`/src` no existe) | | `find /src -name '*.cs'` dentro del contenedor |
| Caché de NuGet dentro de la imagen | 138 MB | no | | `du -sm /root/.nuget` dentro del contenedor |
| Build en frío (`--no-cache`), 2 corridas | 41,0 s y 60,7 s | 26,1 s y 47,4 s | multi más rápido en las dos | `docker build --no-cache`, cronometrado |
| Build sin cambios (todo en caché) | 2,5 s | 2,9 s | igual | `docker build`, cronometrado |
| Build tras cambiar un `.cs`, 3 corridas | 29,0 s, 14,9 s y 14,3 s | 14,8 s, 13,5 s y 14,2 s | prácticamente igual | Se agrega un comentario a `Servidor/Program.cs`, `docker build` y se revierte |

Las dos imágenes arrancan el mismo `Servidor.dll`. En el multi-stage la capa propia de la
aplicación pesa 3,6 MB; el resto es la imagen `aspnet:8.0`.

### Qué muestran los números

- **Tamaño y transferencia.** La imagen final baja de 1,56 GB a 327 MB, y lo que viaja comprimido
  al bajarla en otra máquina baja de 461 MB a 93 MB. Eso se nota al preparar la máquina del
  laboratorio para la defensa o si las imágenes se subieran a un registro como Docker Hub.
- **Superficie de ataque.** La imagen que ejecuta el servidor no tiene compilador, SDK, código
  fuente ni la caché de paquetes. Si alguien entra al contenedor no encuentra herramientas para
  compilar ni el código del servidor.
- **Menos capas.** 8 capas contra 21: menos para descargar, guardar y verificar.
- **Tiempo de build.** El build en frío fue más rápido con multi-stage en las dos corridas, porque
  BuildKit no tiene que exportar como imagen final las capas del SDK y del código. Con caché, en
  cambio, no hay diferencia: lo que hace rápido el build tras cambiar un `.cs` (unos 14 s contra
  cerca de 45 s en frío) es haber separado el `restore` del código, y las dos variantes lo hacen.
  Por eso el orden de los `COPY` es parte del diseño del Dockerfile: primero los `.csproj`, después
  el código.
- **Separación build/runtime.** La etapa `build` se puede reutilizar para otras tareas (por
  ejemplo, correr las pruebas) sin que nada de eso llegue a la imagen que se ejecuta.

Los tiempos varían entre corridas por la carga de la máquina, como muestra la diferencia entre la
primera y la segunda corrida en frío. Los tamaños, las capas y el contenido no dependen de eso.

### Cómo repetir la medición

Desde la raíz del repositorio:

```powershell
docker build -f Servidor/Dockerfile.single-stage -t edison-servidor:single .
docker build -f Servidor/Dockerfile -t edison-servidor:multi .
docker image ls edison-servidor
docker history edison-servidor:multi
Measure-Command { docker build --no-cache -f Servidor/Dockerfile -t edison-servidor:multi . }
```

## 5.4 Escalar los comprobantes de venta (SC2)

El servicio `comprobantes` no tiene `container_name` ni `ports` en el `docker-compose.yml`, así que
Compose puede levantar varias réplicas sin choques de nombre ni de puerto:

```powershell
docker compose up -d --scale comprobantes=3
```

Las tres réplicas consumen la misma cola durable `comprobantes.ventas` (consumidores competidores).
Cada una tiene `prefetch = 1` y confirma el mensaje a mano después de escribir el comprobante: una
instancia ocupada no acapara mensajes y, si se cae antes de confirmar, RabbitMQ le entrega ese
mensaje a otra. El archivo se escribe de forma atómica y se nombra con el id de la venta, así que
procesar dos veces la misma venta no deja un segundo comprobante.

### Prueba realizada (20/11/2026)

Con `COMPROBANTES_DEMORA_SEGUNDOS=8` para que cada comprobante tarde lo suficiente como para ver el
reparto:

1. `docker compose up -d --scale comprobantes=3`.
2. Se pagaron 6 reservas confirmadas desde la web, una atrás de otra. El servidor de pagos acreditó
   las 6 y el servidor principal publicó 6 eventos `venta.registrada`.
3. Con las tres instancias trabajando (la cola mostraba 3 mensajes listos, 3 sin confirmar y 3
   consumidores) se mató una réplica a mitad de su comprobante: `docker kill` sobre
   `comprobantes-2`, que terminó con código 137 sin llegar a confirmar.
4. La cola pasó enseguida a 2 consumidores y la venta que tenía la réplica caída volvió a estar
   disponible para las otras dos.

Resultado, según el campo "Generado por" de cada comprobante y el registro de cada réplica:

| Réplica | Comprobantes generados | Momento |
|---|---|---|
| `comprobantes-1` | 3 | 1.ª, 2.ª y 3.ª tanda (a los 8, 16 y 24 s) |
| `comprobantes-2` (matada) | 0 | Se cayó a mitad del primero, sin confirmarlo |
| `comprobantes-3` | 3 | 1.ª, 2.ª y 3.ª tanda |

Quedaron los 6 comprobantes, uno por venta, sin duplicados ni pérdidas. Con tres réplicas el trabajo
se reparte de a tres por tanda. Al caer una, las dos que quedan absorben su mensaje y el lote
termina en una tanda más.
