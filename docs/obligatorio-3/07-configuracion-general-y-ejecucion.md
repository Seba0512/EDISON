# 7. Configuración y ejecución — Variables, Docker Compose y ejecutables de Windows

> Parte de Sebastián Luciardi del capítulo 7. La configuración propia del servidor de pagos y del
> servidor web, sus puertos y la colección de Postman están en la parte de Juan.

Toda la configuración llega por **variables de entorno** y cada servicio la valida al arrancar: un
valor inválido lo detiene con un mensaje claro en lugar de fallar en el primer pedido. Ningún secreto
está en el código. En Docker, los valores salen del archivo `.env` (una copia de `.env.example`) a
través del `docker-compose.yml`. Fuera de Docker, los ejecutables de Windows los toman de
`edison.env` (7.w).

## 7.u Variables de entorno (`.env`)

Los valores de `.env.example` son de demostración y sirven tal cual para correr la solución. Para
usarla fuera de la demo hay que cambiar todos los secretos.

| Variable | Valor en `.env.example` | La usan | Para qué |
|---|---|---|---|
| `MYSQL_ROOT_PASSWORD`, `MYSQL_PASSWORD` | de demostración | MySQL; servidor, pagos y estadísticas (en su cadena de conexión) | Claves de `root` y del usuario `edison` |
| `EDISON_DATOS` | `./datos` | servidor, comprobantes, cliente | Carpeta de la máquina con imágenes, comprobantes de reserva y de venta, y descargas |
| `PLAZO_RESERVA_SEGUNDOS` | `30` | servidor | Tiempo que una reserva queda pendiente antes de confirmarse o rechazarse |
| `BORRAR_DATOS_TRAS_CIERRE_INSEGURO` | `false` | servidor | `true` descarta los datos de la base `edison` tras un cierre inseguro |
| `RABBITMQ_USUARIO`, `RABBITMQ_CLAVE` | `edison` y de demostración | RabbitMQ; servidor, web, estadísticas, comprobantes | Usuario del broker y de su panel |
| `JWT_CLAVE` | de demostración, al menos 32 caracteres | web, pagos | Firma del token del canal web |
| `JWT_EMISOR`, `JWT_AUDIENCIA`, `JWT_MINUTOS` | `edison`, `edison-web`, `60` | web, pagos | Emisor, audiencia y vigencia del token |
| `WEBHOOK_SECRETO` | de demostración, al menos 16 caracteres | pagos, servidor | Firma HMAC-SHA256 del aviso de pago acreditado |
| `ADMIN_TOKEN` | de demostración | servidor, cliente administrativo | Habilita el cambio de precio por gRPC. Vacío lo deshabilita |
| `PAGOS_NOTIFICAR` | `true` | pagos | SGP4: `false` acredita sin avisar al servidor principal; el aviso se reenvía a mano |
| `PAGOS_DEMORA_SEGUNDOS` | `5` | pagos | Demora simulada del procesamiento de un pago |
| `COMPROBANTES_DEMORA_SEGUNDOS` | `8` | comprobantes | Demora simulada de cada comprobante, para ver el reparto entre instancias |
| `COMPROBANTES_WEBHOOK_HABILITADO` | `false` | comprobantes | Enciende SC3 (opcional) |
| `COMPROBANTES_WEBHOOK_URL` | vacío | comprobantes | Destino global de SC3 cuando la venta no trae uno |
| `COMPROBANTES_WEBHOOK_HOSTS_PERMITIDOS` | vacío | comprobantes, pagos | Lista blanca de hosts para las URLs de webhook (separados por comas) |
| `EDISON_PUERTO_HOST`, `PRINCIPAL_GRPC_PUERTO_HOST`, `PRINCIPAL_WEBHOOK_PUERTO_HOST` | `8080`, `5001`, `5002` | servidor | Puertos publicados: TCP del cliente de consola, gRPC y webhook |
| `WEB_PUERTO_HOST`, `PAGOS_PUERTO_HOST`, `ESTADISTICAS_PUERTO_HOST` | `8081`, `8082`, `5003` | web, pagos, estadísticas | Puertos publicados |
| `RABBITMQ_PUERTO_HOST`, `RABBITMQ_PANEL_PUERTO_HOST` | `5672`, `15672` | RabbitMQ | AMQP y panel de administración |

Las direcciones entre contenedores (`http://servidor:5001`, `rabbitmq`, `Server=mysql`) las fija el
`docker-compose.yml` y no hace falta tocarlas. Después de cambiar el `.env`, se aplica con
`docker compose up -d`.

## 7.v Ejecutar con Docker Compose

Requisito: Docker Desktop. Desde la raíz del repositorio:

| Para | Comando |
|---|---|
| Crear la configuración (una vez) | `Copy-Item .env.example .env` |
| Construir y levantar todo | `docker compose up -d --build` |
| Ver el estado (MySQL y RabbitMQ tienen que estar `healthy`) | `docker compose ps` |
| Cargar los datos de prueba (sobre una base recién creada) | `.\db\Cargar-Datos-De-Prueba.ps1 -Compose` y después `docker compose restart servidor` |
| Abrir el cliente de consola | `docker compose run --rm --no-deps --build cliente` |
| Abrir el cliente administrativo | `docker compose run --rm --no-deps --build cliente-admin` |
| Abrir el cliente web | <http://localhost:8081> |
| Abrir el panel de RabbitMQ | <http://localhost:15672>, con `RABBITMQ_USUARIO` y `RABBITMQ_CLAVE` |
| Escalar los comprobantes (SC2) | `docker compose up -d --scale comprobantes=3` |
| Seguir el registro de un servicio | `docker compose logs -f servidor` |
| Detener sin borrar datos | `docker compose stop` |
| Empezar de cero (**borra los datos**) | `docker compose down -v` y `docker compose up -d --build` |

MySQL ejecuta los scripts de `db/` **solo con el volumen vacío**. Con un volumen creado en la
entrega 2 faltan las bases `pagos` y `estadisticas`, MySQL nunca pasa a `healthy` y los demás
servicios no arrancan. Hay que empezar de cero o, para conservar los datos, aplicar las migraciones
(`.\db\Aplicar-Migraciones.ps1 -Compose`) y los scripts de las bases nuevas, como explica la sección
"Actualizar una instalación anterior" de la guía del repositorio.

Los comprobantes de venta quedan en `datos/comprobantes-venta/` y los de reserva, en
`datos/comprobantes/`. Los datos de prueba crean los usuarios `juan`, `ana` y `sofia`, con clave
`clave123`.

### Pruebas automatizadas

Cada proyecto de pruebas es un ejecutable de consola que informa `PASS` o `FAIL` por caso:

```powershell
dotnet run --project Contratos.Tests -c Release
dotnet run --project ServidorDeEstadisticas.Tests -c Release
dotnet run --project ServidorDeComprobantes.Tests -c Release
dotnet run --project ClienteAdministrativo.Tests -c Release
```

Las pruebas de `Contratos.Tests` contra un RabbitMQ real se agregan con `-- --rabbit`, y las del
almacén de estadísticas contra MySQL con `-- --mysql "<cadena de conexión>"`. Los otros proyectos de
pruebas están en la guía del repositorio.

## 7.w Ejecutables de Windows del release

La entrega incluye las siete aplicaciones compiladas en Release para Windows x64. Las arma
`publicar.ps1`, desde la raíz del repositorio:

```powershell
.\publicar.ps1
```

El script publica cada aplicación **autocontenida** (`dotnet publish -c Release -r win-x64
--self-contained`, sin `.pdb`), así la máquina donde se ejecuten no necesita .NET instalado. Después
arma `Edison-Obligatorio3-Release.zip`, que se sube al GitHub Release. Con `-DependienteDelFramework`
genera ejecutables mucho más chicos que requieren el runtime de ASP.NET Core 8, y con `-SinZip` deja
solo la carpeta `publicado/`.

| Carpeta del zip | Contenido | Tamaño |
|---|---|---|
| `Servidor` | Servidor principal | 100,5 MB |
| `Cliente` | Cliente de consola | 70,8 MB |
| `ServidorDePagos` | Servidor de gestión de pagos | 100,9 MB |
| `ServidorWebDeVentas` | Servidor web y cliente web (`wwwroot`) | 100 MB |
| `ServidorDeEstadisticas` | Servidor de estadísticas | 100,3 MB |
| `ServidorDeComprobantes` | Servidor de comprobantes | 73,3 MB |
| `ClienteAdministrativo` | Cliente administrativo | 71,9 MB |
| `db` | Scripts de las tres bases, datos de prueba y su script de carga | — |
| `edison.env` | La configuración de todas las aplicaciones | — |
| `Iniciar.ps1` | Levanta la infraestructura y cada aplicación con esa configuración | — |
| `LEEME.md` | Los pasos para ejecutarlo | — |

En total son 618 MB descomprimidos y 274 MB el zip.

### La configuración: `edison.env`

Son las mismas variables que el `docker-compose.yml` le pasa a cada contenedor, con valores para
correr todo en una sola máquina (`localhost`). Una línea `CLAVE=valor` vale para todas las
aplicaciones; `Aplicacion.CLAVE=valor`, solo para esa (por ejemplo, la cadena de conexión de cada
servidor apunta a su base). `${CLAVE}` se reemplaza por una clave definida antes, así la clave de
MySQL se escribe una sola vez. Los secretos compartidos (`WEBHOOK_SECRETO`, `JWT_CLAVE`,
`RABBITMQ_CLAVE`, `ADMIN_TOKEN`) aparecen una vez y no pueden quedar distintos entre aplicaciones.

### Cómo se ejecuta

Requisito: Docker Desktop, para MySQL y RabbitMQ. Desde la carpeta descomprimida:

| Paso | Comando | Qué hace |
|---|---|---|
| 1 | `.\Iniciar.ps1 Infraestructura` | Crea o vuelve a iniciar `edison-release-mysql` y `edison-release-rabbitmq` con los puertos publicados, y espera a que respondan de verdad (los mismos chequeos que el compose) |
| 2 | `.\db\Cargar-Datos-De-Prueba.ps1 -Contenedor edison-release-mysql` | Opcional: carga los datos de prueba |
| 3 | `.\Iniciar.ps1 Servidores` | Abre los cinco servidores, cada uno en su ventana; primero el principal, porque los demás lo usan |
| 4 | `.\Iniciar.ps1 Cliente` y `.\Iniciar.ps1 ClienteAdministrativo` | Abre los clientes. El cliente web está en <http://localhost:8081> |

`Iniciar.ps1` le pasa a cada aplicación sus variables y la abre con su carpeta como directorio de
trabajo, donde quedan sus datos. Las variables se restauran después de lanzarla, así no quedan los
secretos en la consola de quien ejecutó el script. Funciona en Windows PowerShell 5.1, la de los
laboratorios. Como usa los mismos puertos que Compose, hay que detener el compose antes
(`docker compose stop`).

### Pruebas realizadas

**20/11/2026, en la máquina de desarrollo.** El zip se descomprimió en otra carpeta y se ejecutó
con Windows PowerShell 5.1, con MySQL en el puerto 3307 en lugar del 3306 (cambiado en
`edison.env`). La infraestructura arrancó desde cero en 24 s y, la segunda vez, reutilizó los
contenedores en 3 s. Con los datos de prueba cargados, los cinco servidores escucharon en sus
puertos. Un pago desde la web se acreditó por el precio congelado de la reserva y generó su
comprobante de venta. El cliente de consola mostró la reserva `Vendida` y el cliente administrativo
vio las ventas y cambió un precio por gRPC. Se repitió simulando una máquina recién instalada: ruta
con espacios, archivos marcados como descargados, política de ejecución `Restricted` y el .NET
instalado fuera del `PATH`. Cada servidor cargó el runtime desde su propia carpeta del zip. Esa
prueba encontró que un puerto ocupado dejaba un contenedor a medio crear; se corrigió antes de
armar el zip final.

**21/11/2026, en otra PC.** Se probó el zip en una computadora sin .NET ni las herramientas del
proyecto: solo se instaló Docker Desktop y se siguieron los pasos de `LEEME.md`. Funcionó todo el
recorrido: la infraestructura y los datos de prueba, los cinco servidores, el ingreso al cliente web,
el pago de una reserva confirmada hasta quedar acreditado, la reserva `Vendida` en el cliente de
consola, las estadísticas y el cambio de precio desde el cliente administrativo (visto en vivo en la
web), y el comprobante de venta generado.
