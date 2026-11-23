# Edison: modelos, reservas y ventas de vehículos

Trabajo de Programación de Redes de la Universidad ORT Uruguay (2026). Edison permite registrar
usuarios, gestionar modelos de vehículos, reservarlos, pagarlos y venderlos. El servidor principal y
el cliente de consola vienen del Obligatorio 1 y 2. El Obligatorio 3 suma el pago de reservas desde
la web, las ventas, las estadísticas en vivo y los comprobantes de venta, con gRPC, RabbitMQ, REST,
webhooks y WebSocket.

## Estructura de la solución

| Carpeta | Contenido |
|---|---|
| `Servidor/` | Servidor principal: usuarios, modelos, reservas y ventas. Protocolo TCP propio, gRPC y webhook de pagos |
| `Cliente/` | Cliente de consola del OB1/OB2 |
| `Common/` | Protocolo TCP compartido entre Cliente y Servidor |
| `Contratos/` | Contratos entre servicios: `.proto`, eventos, topología de RabbitMQ y firma de webhooks |
| `ServidorDePagos/` | API REST de pagos: registro, procesamiento simulado y aviso al servidor principal |
| `ServidorWebDeVentas/` | Servidor web: login, catálogo en vivo por WebSocket, pagos, y el cliente web (`wwwroot`) |
| `ServidorDeEstadisticas/` | Estadísticas por gRPC, armadas con los eventos de RabbitMQ |
| `ServidorDeComprobantes/` | Genera el comprobante de cada venta; admite varias instancias |
| `ClienteAdministrativo/` | Consola de administración: estadísticas en vivo y cambio de precios |
| `*.Tests/` | Pruebas de cada proyecto |
| `db/` | Esquema de las tres bases, migraciones y datos de prueba |
| `postman/` | Colección y environment de Postman |
| `docs/` | Documentación, diagramas y especificación del protocolo |
| `publicar.ps1`, `publicacion/` | Arman el zip con los ejecutables de Windows del release, su configuración y su guía |

## Servicios y puertos

| Servicio de Compose | Qué es | Puerto en la máquina |
|---|---|---|
| `servidor` | Servidor principal | 8080 (TCP del cliente), 5001 (gRPC), 5002 (webhook de pagos) |
| `web` | Servidor web de ventas y cliente web | 8081 → <http://localhost:8081> |
| `pagos` | Servidor de pagos | 8082 |
| `estadisticas` | Servidor de estadísticas | 5003 (gRPC) |
| `comprobantes` | Servidor de comprobantes | no publica puertos |
| `rabbitmq` | Broker de eventos | 5672 y panel en <http://localhost:15672> |
| `mysql` | Bases `edison`, `pagos` y `estadisticas` | no publica puertos |
| `cliente`, `cliente-admin` | Consolas, se ejecutan a pedido | — |

## Requisitos

- Docker Desktop iniciado, con contenedores Linux.
- PowerShell para los comandos de esta guía, ejecutados desde la raíz del repositorio.
- SDK .NET 8.0 solo para compilar, correr las pruebas o ejecutar con `dotnet run`. Los ejecutables
  del release no lo necesitan.

Todo funciona sin internet una vez descargadas las imágenes de Docker.

## Levantar todo con Docker

**La primera vez**, crea el archivo `.env`:

```powershell
Copy-Item .env.example .env
```

Revisa las claves de ese archivo siguiendo sus comentarios. Si ya tenías un `.env` de la entrega 2,
agrégale las variables de la sección "Obligatorio 3" de `.env.example`: sin ellas Compose no
arranca e indica cuál falta.

Construye e inicia todos los servicios:

```powershell
docker compose up -d --build
```

Comprueba que estén arriba:

```powershell
docker compose ps
```

> **Si venías de la entrega 2 (o de una versión anterior de la 3):** MySQL ejecuta los scripts de
> `db/` solo cuando su volumen está vacío. Con un volumen anterior faltan las bases `pagos` y
> `estadisticas`, el contenedor `mysql` nunca queda *healthy* y los demás servicios no arrancan.
> Lo más simple es empezar de cero, lo que **borra los datos anteriores**:
>
> ```powershell
> docker compose down -v
> docker compose up -d --build
> ```
>
> Para conservar los datos, sigue "Actualizar una instalación anterior".

### Cargar los datos de prueba (opcional)

Sobre una base recién creada:

```powershell
.\db\Cargar-Datos-De-Prueba.ps1 -Compose
docker compose restart servidor
```

Carga tres usuarios con clave `clave123`, cinco modelos y reservas en todos los estados:

| Usuario | Qué tiene |
|---|---|
| `juan` | Dos reservas confirmadas listas para pagar (una se reservó a 46000 y el modelo hoy cuesta 48500), una vendida, una cancelada y un pago rechazado |
| `ana` | Creó tres modelos. Una reserva confirmada, una vendida y una rechazada |
| `sofia` | Creó dos modelos. Una reserva pendiente, que se confirma sola a los `PLAZO_RESERVA_SEGUNDOS` del reinicio |

El reinicio del servidor hace que programe la reserva pendiente y genere los comprobantes de
reserva. Las estadísticas y los comprobantes de venta de estos datos aparecen solos: el servidor
publica los eventos correspondientes. La carga no se puede repetir sobre la misma base; para volver
a empezar, `docker compose down -v`.

Son los usuarios del environment de Postman (`juan` y `ana`).

### Usar el sistema

**Cliente de consola** (registrar usuarios, gestionar modelos, reservar, cancelar, historial):

```powershell
docker compose run --rm --no-deps --build cliente
```

Para varios clientes a la vez, repite el comando en otra terminal.

**Cliente web** (catálogo en vivo, pagar reservas confirmadas, ver pagos): abre
<http://localhost:8081> e ingresa con un usuario creado desde la consola. Una tarjeta de 13 a 19
dígitos terminada en `0000` se rechaza; cualquier otra se acredita a los `PAGOS_DEMORA_SEGUNDOS`
segundos y la reserva pasa a `Vendida`.

**Cliente administrativo** (estadísticas de un modelo en vivo, estadísticas generales con filtros y
cambio de precios):

```powershell
docker compose run --rm --no-deps --build cliente-admin
```

**Comprobantes de venta:** quedan en `datos/comprobantes-venta/`. Para repartir el trabajo entre
varias instancias:

```powershell
docker compose up -d --scale comprobantes=3
```

**Panel de RabbitMQ:** <http://localhost:15672>, con `RABBITMQ_USUARIO` y `RABBITMQ_CLAVE` del `.env`.

**Postman:** la colección de `postman/` prueba las APIs REST y el webhook de pagos. Ver
[postman/README.md](postman/README.md).

Para seguir el registro de un servicio:

```powershell
docker compose logs -f servidor
```

### Un flujo completo para probar

1. Carga los datos de prueba, o desde la consola registra un usuario, crea un modelo y resérvalo.
2. Abre <http://localhost:8081> en dos navegadores. A los `PLAZO_RESERVA_SEGUNDOS` segundos de la
   reserva, las unidades disponibles bajan en los dos sin refrescar.
3. Ingresa en la web con el usuario que reservó y paga la reserva en "Mis reservas confirmadas".
4. El pago pasa de `Pendiente` a `Acreditado`, la reserva figura `Vendida` en la consola y aparece
   el comprobante en `datos/comprobantes-venta/`.
5. En el cliente administrativo, sigue ese modelo: las ventas y lo facturado suben en vivo. Cambia
   un precio: se actualiza en los dos navegadores, y las reservas ya hechas conservan el suyo.

## Variables de entorno

Compose las toma del archivo `.env`. Las que no tienen valor por defecto son obligatorias.

| Variable | Valor en `.env.example` | Para qué |
|---|---|---|
| `MYSQL_ROOT_PASSWORD`, `MYSQL_PASSWORD` | de demostración | Claves de MySQL (root y usuario `edison`) |
| `EDISON_DATOS` | `./datos` | Carpeta de la máquina con imágenes, comprobantes y descargas |
| `PLAZO_RESERVA_SEGUNDOS` | `30` | Tiempo que una reserva queda pendiente antes de resolverse |
| `BORRAR_DATOS_TRAS_CIERRE_INSEGURO` | `false` | `true` descarta los datos del servidor principal tras un cierre inseguro |
| `RABBITMQ_USUARIO`, `RABBITMQ_CLAVE` | `edison` y de demostración | Usuario del broker y de su panel |
| `JWT_CLAVE` | de demostración (mínimo 32 caracteres) | Firma del token web; la comparten `web` y `pagos` |
| `JWT_EMISOR`, `JWT_AUDIENCIA`, `JWT_MINUTOS` | `edison`, `edison-web`, `60` | Datos y vigencia del token |
| `WEBHOOK_SECRETO` | de demostración (mínimo 16 caracteres) | Firma HMAC del aviso de pago; la comparten `pagos` y `servidor` |
| `ADMIN_TOKEN` | de demostración | Habilita el cambio de precio del cliente administrativo. Vacío lo deshabilita |
| `PAGOS_NOTIFICAR` | `true` | `false` acredita los pagos sin avisar al servidor principal; el aviso se reenvía a mano |
| `PAGOS_DEMORA_SEGUNDOS` | `5` | Demora simulada del procesamiento de un pago |
| `COMPROBANTES_DEMORA_SEGUNDOS` | `8` | Demora simulada de cada comprobante, para ver el reparto entre instancias |
| `COMPROBANTES_WEBHOOK_HABILITADO`, `COMPROBANTES_WEBHOOK_URL`, `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS` | `false`, vacío, vacío | Webhook externo opcional con el comprobante. Apagado por defecto |
| `EDISON_PUERTO_HOST`, `PRINCIPAL_GRPC_PUERTO_HOST`, `PRINCIPAL_WEBHOOK_PUERTO_HOST`, `WEB_PUERTO_HOST`, `PAGOS_PUERTO_HOST`, `ESTADISTICAS_PUERTO_HOST`, `RABBITMQ_PUERTO_HOST`, `RABBITMQ_PANEL_PUERTO_HOST` | `8080`, `5001`, `5002`, `8081`, `8082`, `5003`, `5672`, `15672` | Puertos publicados en la máquina |

Después de cambiar el `.env`, vuelve a ejecutar `docker compose up -d`.

## Cliente de consola fuera de Docker

Con todo corriendo en Compose, el cliente también puede ejecutarse directamente en Windows, porque
el servidor publica el puerto 8080:

```powershell
dotnet run --project Cliente
```

El cliente lee dos variables de entorno. `SERVIDOR_HOST` es la IP o el nombre de la máquina del
servidor, `127.0.0.1` por defecto. `SERVIDOR_PUERTO` es el puerto publicado, 8080 por defecto, que
coincide con `EDISON_PUERTO_HOST` del `.env`. Las imágenes y los comprobantes descargados quedan en
la carpeta `descargas` del cliente, o en la que indique `DIRECTORIO_DESCARGAS`.

Para usarlo desde otra computadora de la misma red, permite el puerto 8080 en el firewall de la
máquina del servidor y apunta el cliente a su IP:

```powershell
$env:SERVIDOR_HOST = '192.168.1.20'   # IP de la máquina del servidor
dotnet run --project Cliente
```

## Ejecutar el servidor principal desde Rider o con .NET

Sirve para depurar el servidor principal. Necesita MySQL y RabbitMQ; los demás servicios pueden
seguir en Compose o no estar.

MySQL en un contenedor propio, `edison-mysql`, con las tres bases. **Solo si aún no lo tienes**:

```powershell
docker run -d --name edison-mysql -p 3306:3306 `
  -e MYSQL_ROOT_PASSWORD=root -e MYSQL_DATABASE=edison `
  -e MYSQL_USER=edison -e MYSQL_PASSWORD=edison `
  -v edison-mysql:/var/lib/mysql `
  -v "${PWD}/db/init.sql:/docker-entrypoint-initdb.d/init.sql:ro" `
  -v "${PWD}/db/02-pagos.sql:/docker-entrypoint-initdb.d/02-pagos.sql:ro" `
  -v "${PWD}/db/03-estadisticas.sql:/docker-entrypoint-initdb.d/03-estadisticas.sql:ro" `
  mysql:8.4
```

Si ya existe y está detenido, inícialo con `docker start edison-mysql`. Si lo creaste en la entrega
2, aplica las migraciones con `.\db\Aplicar-Migraciones.ps1`. Las credenciales de ese comando son
solo para desarrollo local y coinciden con la cadena de conexión por defecto del servidor.

RabbitMQ puede ser el de Compose:

```powershell
docker compose up -d rabbitmq
```

El servidor exige dos secretos, con los mismos valores del `.env`:

```powershell
$env:RABBITMQ_CLAVE = 'rabbit_demo_cambiar'
$env:WEBHOOK_SECRETO = 'secreto_del_webhook_de_pagos_cambiar'
dotnet run --project Servidor
```

Escucha en 8080 (TCP), 5001 (gRPC) y 5002 (webhook). No puede correr a la vez que el servicio
`servidor` de Compose, porque usan los mismos puertos. Los datos de prueba se cargan en este
contenedor con `.\db\Cargar-Datos-De-Prueba.ps1`, sin `-Compose`.

## Actualizar una instalación anterior

Para pasar de la entrega 2 a la 3 **conservando los datos** de un volumen de Compose:

1. Cierra los clientes y detén todo menos MySQL: `docker compose stop servidor`.
2. Respalda la base de datos.
3. Actualiza el código con `git pull --ff-only` y completa el `.env` con las variables nuevas.
4. Aplica las migraciones de la base `edison`:

   ```powershell
   .\db\Aplicar-Migraciones.ps1 -Compose
   ```

5. Crea las bases `pagos` y `estadisticas`, que MySQL no crea solo en un volumen existente:

   ```powershell
   Get-Content -Raw db/02-pagos.sql, db/03-estadisticas.sql |
     docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql --user=root'
   ```

6. Inicia todo con `docker compose up -d --build`.

Las migraciones y esos dos scripts se pueden repetir: solo agregan lo que falta. Si algún paso
informa un error, resuélvelo antes de iniciar los servicios.

## Cerrar la aplicación

- Clientes: elegir **Salir** en el menú.
- Todo con Docker: `docker compose stop`. Es un cierre seguro: cada servicio termina lo que estaba
  haciendo dentro de los 20 segundos que le da Compose. `docker compose down` además elimina los
  contenedores y conserva los datos; `docker compose down -v` **borra también las bases**.
- Servidor principal ejecutado localmente: escribir `salir` en su consola o presionar Ctrl+C.
- Cerrar la ventana del servidor principal, matar el proceso o cortar la energía es un cierre
  inseguro: el próximo arranque lo informa y **conserva los datos**. Para descartar usuarios,
  modelos, reservas, historial, imágenes y comprobantes en ese caso, define
  `BORRAR_DATOS_TRAS_CIERRE_INSEGURO=true`. El valor predeterminado es `false` porque los pagos y
  las estadísticas viven en otras bases y quedarían con datos huérfanos.

Si RabbitMQ no está disponible, el servidor principal sigue funcionando: guarda cada evento en su
base y lo publica cuando el broker vuelve. Lo mismo pasa con los eventos que queden sin publicar al
cerrar.

### Detalles del cierre inseguro y de la recuperación de comprobantes

La marca `.servidor-en-ejecucion`, en la carpeta de comprobantes, se retira únicamente después de
una ejecución y un cierre completos. Si falla la limpieza tras un cierre inseguro, el servidor no
acepta clientes y conserva esa marca para reintentar en el próximo arranque. La limpieza de
comprobantes no la borra. Si MySQL ya confirmó el borrado pero quedan archivos sin eliminar, la base
permanece vacía y el siguiente arranque repite la limpieza. No hay una transacción conjunta entre
MySQL y los archivos. Un fallo o cancelación durante la inicialización, después de crear la marca,
también la conserva. Si ocurre antes de crearla, no se crea una nueva.

Al arrancar, los comprobantes de reserva se revisan durante cinco segundos, incluidos la consulta y
los archivos. El archivo auxiliar `.recuperacion-comprobantes`, en la carpeta de comprobantes,
guarda el último intento terminado para continuar por ID en el próximo arranque y volver al
principio al llegar al final. Los existentes se conservan y las diferencias se informan. Un intento
interrumpido recibe el presupuesto completo después. Si él solo lo agota, cede el turno hasta otra
vuelta. Guardar el cursor tiene un límite cooperativo adicional de un segundo. Si ese estado no
puede leerse o guardarse, se informa y se detiene la recuperación, sin impedir atender clientes. La
limpieza por cierre inseguro elimina también este cursor, conservando la marca de ejecución.

## Pruebas

Cada proyecto de pruebas es un ejecutable de consola que informa `PASS` o `FAIL` por caso:

```powershell
dotnet run --project Servidor.Tests -c Release
dotnet run --project Contratos.Tests -c Release
dotnet run --project ServidorDePagos.Tests -c Release
dotnet run --project ServidorWebDeVentas.Tests -c Release
dotnet run --project ServidorDeEstadisticas.Tests -c Release
dotnet run --project ServidorDeComprobantes.Tests -c Release
dotnet run --project ClienteAdministrativo.Tests -c Release
```

Para ejecutar solamente las de progreso de comprobantes del servidor principal, usa
`dotnet run --project Servidor.Tests -c Release -- --progreso`.

## Ejecutables del release

El release de GitHub trae el zip `Edison-Obligatorio3-Release.zip` con los siete módulos
compilados en Release para Windows x64: servidor principal, cliente de consola, servidor de pagos,
servidor web de ventas (con el cliente web), servidor de estadísticas, servidor de comprobantes y
cliente administrativo. Son **autocontenidos**: no requieren .NET instalado, solo Docker Desktop
para MySQL y RabbitMQ. Las secciones de esta guía que usan Compose o los Dockerfile requieren el
código fuente, disponible en el adjunto "Source code" del mismo release.

Además de una carpeta por módulo, el zip trae:

| Archivo | Para qué |
|---|---|
| `edison.env` | La configuración de todos los módulos, con valores para correr todo en una sola máquina. `CLAVE=valor` vale para todos y `Modulo.CLAVE=valor` solo para ese |
| `Iniciar.ps1` | Levanta MySQL y RabbitMQ en Docker, y abre cada módulo con su configuración |
| `LEEME.md` | Los pasos completos y qué hacer si algo falla |
| `db/` | Los scripts de las tres bases y los datos de prueba |

Desde la carpeta donde se descomprimió el zip, en PowerShell:

```powershell
Get-ChildItem -Recurse | Unblock-File
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\Iniciar.ps1 Infraestructura
.\db\Cargar-Datos-De-Prueba.ps1 -Contenedor edison-release-mysql
.\Iniciar.ps1 Servidores
.\Iniciar.ps1 Cliente
.\Iniciar.ps1 ClienteAdministrativo
```

Los dos primeros comandos son necesarios porque Windows bloquea los scripts descargados. La carga
de los datos de prueba es opcional. Cada módulo se abre en su propia ventana y el cliente web queda
en <http://localhost:8081>. Usa los mismos puertos que Compose: si los contenedores de esta guía
están levantados, detenlos antes con `docker compose stop`. Si otro programa ya usa un puerto (por
ejemplo, un MySQL en el 3306), cámbialo en `edison.env`.

Para armar el zip desde el código, en la raíz del repositorio:

```powershell
.\publicar.ps1
```

Deja la carpeta en `publicado/` y el zip en la raíz; ninguno de los dos se versiona. Con
`-DependienteDelFramework` arma ejecutables más chicos que requieren el runtime de ASP.NET Core 8.

El cierre del servidor se explica en "Cerrar la aplicación". Los demás servidores se cierran con
Ctrl+C en su ventana.

## Documentación

- [Documento del Obligatorio 3](docs/Obligatorio3-Edison.pdf) (PDF) y su [fuente editable](docs/Obligatorio3-Edison.docx) (Word).
- [Diagramas UML](docs/uml/), con su fuente PlantUML (`.puml`) junto a cada imagen.
- [Colección de Postman](postman/README.md).
- [Especificación del protocolo TCP](docs/protocolo.md).
- Los documentos de las entregas 1 y 2 están adjuntos a los releases `Obligatorio1` y `Obligatorio2` del repositorio.
