# Edison: modelos y reservas de vehículos

Obligatorio de Programación de Redes (Universidad ORT Uruguay, 2026). Es un sistema cliente-servidor
sobre TCP con un protocolo propio. El servidor atiende a varios clientes a la vez con Tasks y
`async`/`await`. Guarda usuarios, modelos, reservas e historial en MySQL. Cuando se aprueba una
reserva, genera un comprobante en disco.

## Estructura de la solución

| Proyecto / carpeta | Contenido |
|---|---|
| `Common/` | Protocolo compartido: tramas, mensajes, transferencia de archivos por partes, configuración por variables de entorno |
| `Servidor/` | Red (`ServidorTcp`, `SesionDeCliente`), comandos, dominio, persistencia MySQL (`Persistencia/`), imágenes y comprobantes en disco |
| `Cliente/` | Aplicación de consola: menú, lectura validada de datos y conexión con el servidor |
| `db/init.sql` | Script que crea la base `edison` y sus tablas en utf8mb4 |
| `docs/` | Protocolo, diagramas PlantUML y documentación de la entrega |

## Requisitos

- .NET SDK 8.0
- Docker: la base de datos corre en un contenedor MySQL 8.4

## Actualizar una instalación MySQL con volumen existente

`init.sql` solo se ejecuta con un volumen vacío; actualizar el código no migra una base existente.
Antes de iniciar esta versión sobre un volumen ya inicializado:

1. Detener el servidor, conservando MySQL, su volumen y los archivos de imágenes y comprobantes.
2. Respaldar la base de datos.
3. Aplicar `db/migrations/001_datos_de_aprobacion.sql` sobre esa base.
4. Verificar que `reservas` tenga `precio_aprobado` y `fecha_aprobacion`, ambas anulables.
5. Solo entonces iniciar la aplicación actualizada.

La migración puede repetirse y no completa datos históricos desconocidos. El procedimiento
detallado, los tipos esperados y los comandos de Compose y ejecución manual están en la
[sección 3.5.1 de la documentación](docs/obligatorio-2.md#351-generación-y-recuperación-de-comprobantes-de-reservas-aprobadas).

## Configuración

Las dos aplicaciones se configuran solo con variables de entorno. Si una variable no está definida,
se usa su valor por defecto, y con esos valores todo corre en una misma máquina sin configurar nada.

**Servidor**

| Variable | Por defecto | Uso |
|---|---|---|
| `SERVIDOR_IP_ESCUCHA` | `0.0.0.0` | IP donde escucha (todas las interfaces) |
| `SERVIDOR_PUERTO` | `8080` | Puerto TCP del servidor |
| `DIRECTORIO_IMAGENES` | `imagenes` | Carpeta de las imágenes de los modelos |
| `DIRECTORIO_COMPROBANTES` | `comprobantes` | Carpeta de los comprobantes: `<usuario>/<idReserva>.txt` |
| `PLAZO_RESERVA_SEGUNDOS` | `30` | Tiempo hasta que una reserva pendiente se confirma o se rechaza (de 1 a 86400) |
| `MYSQL_CADENA_CONEXION` | `Server=127.0.0.1;Port=3306;Database=edison;User=edison;Password=edison;CharSet=utf8mb4` | Conexión con MySQL |

**Cliente**

| Variable | Por defecto | Uso |
|---|---|---|
| `SERVIDOR_HOST` | `127.0.0.1` | IP o nombre del servidor (en Docker, el nombre del contenedor) |
| `SERVIDOR_PUERTO` | `8080` | Puerto TCP del servidor |
| `DIRECTORIO_DESCARGAS` | `descargas` | Carpeta donde se guardan las imágenes descargadas |

Las rutas relativas se resuelven desde la carpeta donde se ejecuta cada aplicación.

## Ejecución local (aplicaciones con dotnet, base en Docker)

1. Levantar MySQL. El script `db/init.sql` crea las tablas la primera vez, cuando el volumen está vacío:

   ```powershell
   docker run -d --name edison-mysql -p 3306:3306 `
     -e MYSQL_ROOT_PASSWORD=root -e MYSQL_DATABASE=edison `
     -e MYSQL_USER=edison -e MYSQL_PASSWORD=edison `
     -v edison-mysql:/var/lib/mysql `
     -v "${PWD}/db/init.sql:/docker-entrypoint-initdb.d/init.sql:ro" `
     mysql:8.4
   ```

   En bash, cambiar los acentos graves del final de línea por `\` y `${PWD}` por `$(pwd)`.

2. Levantar el servidor desde la raíz del repositorio:

   ```powershell
   dotnet run --project Servidor
   ```

   Si MySQL todavía está iniciando, el servidor reintenta la conexión hasta 15 veces, con 2 s entre
   cada intento. Cuando se conecta muestra `Servidor escuchando en 0.0.0.0:8080`.

3. Levantar uno o más clientes, cada uno en su propia terminal:

   ```powershell
   dotnet run --project Cliente
   ```

Para cambiar un valor, se define la variable antes de ejecutar. Por ejemplo, para que las reservas
se resuelvan a los 10 segundos:

```powershell
$env:PLAZO_RESERVA_SEGUNDOS = "10"; dotnet run --project Servidor
```

```bash
PLAZO_RESERVA_SEGUNDOS=10 dotnet run --project Servidor
```

## Cierre

- **Servidor:** escribir `salir` en su consola, o enviarle Ctrl+C o SIGTERM (`docker stop`). En
  cualquiera de los casos, primero deja de aceptar conexiones, después cierra las de los clientes y
  por último espera a que terminen las reservas que se estaban resolviendo. Las reservas que siguen
  pendientes quedan así en la base y se reprograman en el próximo arranque, con el tiempo que les
  quedaba.
- **Cliente:** opción *Salir* del menú.
- **Base local:** `docker stop edison-mysql`; `docker start edison-mysql` la vuelve a iniciar.
  Las operaciones destructivas se separan más abajo del recorrido normal.

## Archivos que genera el sistema

| Qué | Dónde (relativo a la carpeta de ejecución) |
|---|---|
| Imágenes de los modelos (servidor) | `imagenes/` |
| Comprobantes de reservas aprobadas (servidor) | `comprobantes/<usuario>/<idReserva>.txt` |
| Imágenes descargadas (cliente) | `descargas/` |

Las imágenes y los comprobantes no se guardan en la base. Los datos de los modelos, incluido el
nombre de su imagen, sí están en MySQL, y por eso las imágenes se conservan entre reinicios.

## Ejecución completa con Docker, sin Compose

Los dos Dockerfiles usan **una etapa con `mcr.microsoft.com/dotnet/sdk:8.0`**. La raíz del
repositorio es el contexto porque ambos ejecutables referencian `Common`. Se restauran primero los
proyectos y después se copia el código para aprovechar la caché. Se publica Release en `/app` y
`ENTRYPOINT` ejecuta directamente la DLL. No se requiere instalar .NET en el host para este recorrido.
El SDK queda en la imagen: ocupa más que un runtime, pero permite compilar sin multistage, prohibido
por la letra de OB2. `.dockerignore` permite únicamente los tres proyectos y excluye sus generados,
datos y configuración privada; `.local-context/`, Git y Graphify quedan fuera del contexto.

### Requisitos y preparación en PowerShell

Docker Desktop debe estar iniciado en modo **Linux containers** (WSL 2 o backend compatible), con
acceso a Internet para descargar imágenes y paquetes NuGet. Ejecutar desde la raíz del repositorio:

```powershell
docker version
docker info --format '{{.OSType}}'
docker compose version
docker ps -a
docker volume ls
docker network ls
```

`docker version` debe mostrar Client y Server; `OSType` debe ser `linux`. Compose solo se necesita
para el recorrido adicional. Si los nombres siguientes ya existen, reutilizarlos únicamente si
pertenecen a esta instalación; para una demo independiente elegir otro prefijo y otra carpeta.
No detener procesos ajenos si 8080 está ocupado: cambiar solo el puerto del host, por ejemplo 18080.

```powershell
$EdisonRaiz = (Get-Location).Path
$EdisonPrefijo = 'edison-demo'
$EdisonPuertoHost = 8080
$EdisonDatos = Join-Path $EdisonRaiz 'datos'
New-Item -ItemType Directory -Force -Path "$EdisonDatos/imagenes","$EdisonDatos/comprobantes","$EdisonDatos/descargas" | Out-Null
if (-not (Test-Path .env)) { Copy-Item .env.example .env }
```

Editar `.env`. Sus contraseñas iniciales son **ejemplos públicos de demostración**, no secretos de
producción. Usar contraseñas distintas para root y la aplicación. Para poder copiar estos comandos
sin introducir escapes SQL/shell, usar solo letras ASCII, números, `_` y `-` en esos dos valores.
No versionar `.env`. El cliente no recibe credenciales MySQL. En PowerShell se cargan únicamente
las dos variables necesarias (no se ejecuta el archivo como un script):

```powershell
foreach ($EdisonLinea in Get-Content .env) {
  if ($EdisonLinea -match '^(MYSQL_ROOT_PASSWORD|MYSQL_PASSWORD)=([A-Za-z0-9_-]+)$') {
    [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
  }
}
if (-not $env:MYSQL_ROOT_PASSWORD -or -not $env:MYSQL_PASSWORD) { throw 'Revisar las dos contraseñas en .env' }
docker network create "$EdisonPrefijo-red"
docker volume create "$EdisonPrefijo-mysql"
```

**Carpetas exclusivas de EDISON:** al arrancar, el servidor reconcilia las imágenes con las
referencias de MySQL y puede borrar archivos no referenciados. No montar fotos personales, el
escritorio, `.local-context/` ni el repositorio entero como carpeta de imágenes. Conservar juntos
el volumen de BD y los archivos asociados; un montaje persistente no constituye un backup.

### MySQL, esquema y disponibilidad

```powershell
docker run -d --name "$EdisonPrefijo-mysql" --network "$EdisonPrefijo-red" --network-alias mysql `
  -e MYSQL_ROOT_PASSWORD -e MYSQL_PASSWORD -e MYSQL_DATABASE=edison -e MYSQL_USER=edison `
  --mount "type=volume,source=$EdisonPrefijo-mysql,target=/var/lib/mysql" `
  --mount "type=bind,source=$EdisonRaiz/db/init.sql,target=/docker-entrypoint-initdb.d/init.sql,readonly" `
  mysql:8.4
$EdisonSql = 'SELECT 1 FROM usuarios LIMIT 0; SELECT 1 FROM modelos LIMIT 0; SELECT 1 FROM reservas LIMIT 0; SELECT 1 FROM actividades LIMIT 0;'
$EdisonDisponible = $false
foreach ($EdisonIntento in 1..60) {
  docker exec "$EdisonPrefijo-mysql" sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -u "$MYSQL_USER" --database="$MYSQL_DATABASE" --execute="$1"' sh "$EdisonSql" 2>$null
  if ($LASTEXITCODE -eq 0) { $EdisonDisponible = $true; break }
  Start-Sleep -Seconds 2
}
if (-not $EdisonDisponible) { throw 'MySQL no está listo: consultar docker logs del contenedor' }
docker exec "$EdisonPrefijo-mysql" sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -u "$MYSQL_USER" edison --execute="SHOW TABLES;"'
```

Deben aparecer `usuarios`, `modelos`, `reservas` y `actividades`. La comprobación usa TCP,
credenciales de aplicación y consultas a las cuatro tablas, incluso vacías. `mysqladmin ping`
puede devolver éxito aunque responda Access denied; por sí solo no valida usuario ni esquema.
El SQL se monta en solo lectura y se ejecuta **solo con un volumen nuevo**. No es una migración.
Cambiar `init.sql` o las variables de inicialización no cambia automáticamente un volumen ya
inicializado. Ante tablas faltantes, diagnosticar el volumen y los logs; no borrarlo para arreglarlo.
No se publica 3306: servidor y BD se comunican dentro de la red.

### Construir e iniciar las aplicaciones

```powershell
docker build -f Servidor/Dockerfile -t edison-servidor:local .
docker run -d --name "$EdisonPrefijo-servidor" --network "$EdisonPrefijo-red" --network-alias servidor `
  --stop-timeout 20 -p "${EdisonPuertoHost}:8080" `
  -e SERVIDOR_IP_ESCUCHA=0.0.0.0 -e SERVIDOR_PUERTO=8080 `
  -e "MYSQL_CADENA_CONEXION=Server=mysql;Port=3306;Database=edison;User=edison;Password=$env:MYSQL_PASSWORD;CharSet=utf8mb4" `
  -e DIRECTORIO_IMAGENES=/app/imagenes -e DIRECTORIO_COMPROBANTES=/app/comprobantes `
  -e PLAZO_RESERVA_SEGUNDOS=30 -e TZ=America/Montevideo `
  --mount "type=bind,source=$EdisonDatos/imagenes,target=/app/imagenes" `
  --mount "type=bind,source=$EdisonDatos/comprobantes,target=/app/comprobantes" `
  edison-servidor:local
docker logs "$EdisonPrefijo-servidor"
docker build -f Cliente/Dockerfile -t edison-cliente:local .
docker run --rm -it --network "$EdisonPrefijo-red" `
  -e SERVIDOR_HOST=servidor -e SERVIDOR_PUERTO=8080 `
  -e DIRECTORIO_DESCARGAS=/app/descargas -e TZ=America/Montevideo `
  --mount "type=bind,source=$EdisonDatos/descargas,target=/app/descargas" `
  edison-cliente:local
```

Antes de abrir el cliente, los logs deben mostrar `Servidor escuchando en 0.0.0.0:8080`.
El servidor conserva sus 15 intentos de conexión con pausa de 2 s; disponibilidad de MySQL no
garantiza que siga disponible después. El servidor funciona sin stdin y espera SIGTERM/SIGINT.
El cliente requiere terminal interactiva. No publica puertos porque inicia la conexión TCP.

Para un **segundo cliente**, abrir otra terminal en la raíz, definir allí `$EdisonPrefijo` y
`$EdisonDatos` con los mismos valores y repetir únicamente `docker run --rm -it ... edison-cliente:local`.
Cada ejecución crea una sesión independiente, sin nombre fijo que impida varias instancias.
Dentro de Docker se usa `servidor:8080`, nunca `localhost`. Desde un cliente ejecutado en Windows
se usa `127.0.0.1` y el puerto publicado (`$EdisonPuertoHost`). Para otra PC, usar la IP alcanzable
del host y permitir ese puerto en su firewall. `EXPOSE 8080` documenta; `-p` publica.

### Alternativa completa en Bash (Linux/macOS)

Ejecutar desde la raíz, después de verificar el motor con `docker version` e inventariar recursos.
Las rutas se mantienen entre comillas, incluidas las que contienen espacios. El archivo `.env`
debe ser propio y confiable; el ejemplo usa sintaxis compatible con Bash.

```bash
edison_raiz="$(pwd)"
edison_prefijo=edison-demo
edison_puerto_host=8080
edison_datos="$edison_raiz/datos"
mkdir -p "$edison_datos/imagenes" "$edison_datos/comprobantes" "$edison_datos/descargas"
test -f .env || cp .env.example .env
# Editar .env antes de continuar.
set -a
. ./.env
set +a
: "${MYSQL_PASSWORD:?Falta MYSQL_PASSWORD}" "${MYSQL_ROOT_PASSWORD:?Falta MYSQL_ROOT_PASSWORD}"
docker network create "$edison_prefijo-red"
docker volume create "$edison_prefijo-mysql"
docker run -d --name "$edison_prefijo-mysql" --network "$edison_prefijo-red" --network-alias mysql \
  -e MYSQL_ROOT_PASSWORD -e MYSQL_PASSWORD -e MYSQL_DATABASE=edison -e MYSQL_USER=edison \
  --mount "type=volume,source=$edison_prefijo-mysql,target=/var/lib/mysql" \
  --mount "type=bind,source=$edison_raiz/db/init.sql,target=/docker-entrypoint-initdb.d/init.sql,readonly" \
  mysql:8.4
edison_listo=0
for edison_intento in $(seq 1 60); do
  if docker exec "$edison_prefijo-mysql" sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -u "$MYSQL_USER" edison --execute="SELECT 1 FROM usuarios LIMIT 0; SELECT 1 FROM modelos LIMIT 0; SELECT 1 FROM reservas LIMIT 0; SELECT 1 FROM actividades LIMIT 0;"' 2>/dev/null; then
    edison_listo=1
    break
  fi
  sleep 2
done
test "$edison_listo" = 1 || { echo 'MySQL no está listo; revisar logs'; exit 1; }
docker exec "$edison_prefijo-mysql" sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -u "$MYSQL_USER" edison --execute="SHOW TABLES;"'
docker build -f Servidor/Dockerfile -t edison-servidor:local .
docker run -d --name "$edison_prefijo-servidor" --network "$edison_prefijo-red" --network-alias servidor \
  --stop-timeout 20 -p "$edison_puerto_host:8080" \
  -e SERVIDOR_IP_ESCUCHA=0.0.0.0 -e SERVIDOR_PUERTO=8080 \
  -e "MYSQL_CADENA_CONEXION=Server=mysql;Port=3306;Database=edison;User=edison;Password=$MYSQL_PASSWORD;CharSet=utf8mb4" \
  -e DIRECTORIO_IMAGENES=/app/imagenes -e DIRECTORIO_COMPROBANTES=/app/comprobantes \
  -e PLAZO_RESERVA_SEGUNDOS=30 -e TZ=America/Montevideo \
  --mount "type=bind,source=$edison_datos/imagenes,target=/app/imagenes" \
  --mount "type=bind,source=$edison_datos/comprobantes,target=/app/comprobantes" edison-servidor:local
docker logs "$edison_prefijo-servidor"
docker build -f Cliente/Dockerfile -t edison-cliente:local .
docker run --rm -it --network "$edison_prefijo-red" \
  -e SERVIDOR_HOST=servidor -e SERVIDOR_PUERTO=8080 -e TZ=America/Montevideo \
  -e DIRECTORIO_DESCARGAS=/app/descargas \
  --mount "type=bind,source=$edison_datos/descargas,target=/app/descargas" edison-cliente:local
```

En otra terminal, definir `edison_prefijo` y `edison_datos` y repetir el último comando para el
segundo cliente. Estos comandos Bash están documentados; su ejecución completa en Linux/macOS
no fue verificada durante la fase 5.

### Parada, recreación, logs y limpieza sin pérdida de datos

Cerrar primero los clientes con *Salir*. En PowerShell:

```powershell
docker stop -t 20 "$EdisonPrefijo-servidor"
docker stop -t 30 "$EdisonPrefijo-mysql"
docker start "$EdisonPrefijo-mysql"
# Repetir la comprobación de disponibilidad antes de iniciar el servidor.
docker start "$EdisonPrefijo-servidor"
docker logs --tail 100 "$EdisonPrefijo-servidor"
docker logs --tail 100 "$EdisonPrefijo-mysql"
```

Para recrear las aplicaciones: parar el servidor, ejecutar `docker rm "$EdisonPrefijo-servidor"`
y repetir su `docker run` con **la misma red, BD y carpetas**. Los clientes son efímeros por `--rm`;
las descargas quedan en el montaje. Para limpieza no destructiva, con ambos contenedores detenidos:

```powershell
docker rm "$EdisonPrefijo-servidor" "$EdisonPrefijo-mysql"
docker network rm "$EdisonPrefijo-red"
```

En Bash, usar los mismos comandos sustituyendo `$EdisonPrefijo` por `$edison_prefijo`.
El volumen nombrado y las carpetas del host se conservan. Al levantar otra vez, recrear la red y
repetir los `docker run` usando el mismo volumen. No se vuelve a ejecutar `init.sql`.

**Restablecimiento destructivo, solo por decisión explícita del usuario:** después de la limpieza,
verificar con `docker volume inspect edison-demo-mysql` que se trata de esa demostración y entonces
`docker volume rm edison-demo-mysql` elimina su BD. Revisar en el Explorador las carpetas exclusivas
`datos/imagenes`, `datos/comprobantes` y `datos/descargas` antes de borrar su contenido. No hacer
esto durante pruebas de persistencia ni conservar una BD nueva con imágenes de una BD diferente.
Este restablecimiento no forma parte de la ejecución normal y no se ejecutó en la validación.

## Recorrido adicional con Docker Compose

Compose usa el nombre de proyecto `edison`; se puede aislar otra instalación pasando `-p otro-nombre`
**en todos** los comandos y eligiendo otro `EDISON_DATOS` y `EDISON_PUERTO_HOST`. No ejecutar a la vez
el despliegue manual y Compose sobre la misma carpeta de imágenes o BD. Preparar `.env` y las tres
carpetas como se indicó arriba. En Compose, `EDISON_DATOS=./datos` determina el origen de los bind
mounts y `EDISON_PUERTO_HOST=8080` el puerto host; el puerto dentro de la red sigue siendo 8080.

```powershell
docker compose config --quiet
docker compose build servidor cliente
docker compose up -d
docker compose ps -a
docker compose logs --tail 100 mysql servidor
docker compose run --rm cliente
```

El perfil `cliente` mantiene el cliente fuera de `up -d`. Invocarlo explícitamente con `run` activa
ese servicio; no hace falta `--profile`. Repetir **`docker compose run --rm cliente`** en otra terminal
abre el segundo cliente. No hay `container_name` fijo ni publicación de puertos del cliente.
`stdin_open: true` y `tty: true` permiten el menú y las contraseñas enmascaradas. Ejecutar en una
terminal real; si el servidor todavía no escucha, el cliente permite Enter para reintentar.

El servidor espera `mysql: service_healthy`. El healthcheck verifica las cuatro tablas con el
usuario de aplicación por TCP. Después siguen vigentes los reintentos del servidor. La red por
defecto de Compose resuelve `mysql` y `servidor`, sin IPs fijas ni redes adicionales. MySQL no
publica 3306; solo el servidor publica el puerto TCP de la aplicación.

```powershell
docker compose restart servidor
docker compose up -d --force-recreate servidor
docker compose stop
docker compose start mysql
# Esperar a que docker compose ps indique healthy para MySQL.
docker compose start servidor
docker compose down
```

`stop` conserva contenedores; `down` elimina contenedores/red pero conserva `edison_mysql-datos`
y los bind mounts. `up -d` los reutiliza. Para recrear también MySQL conservando sus datos,
`docker compose down` seguido de `docker compose up -d` (sin `-v`). Cambios de código requieren
`docker compose build` y recrear; cambios en `.env` se aplican con `up -d`, no solo `restart`.
No volcar `docker compose config` sin `--quiet` en un informe: puede mostrar las contraseñas.

**Restablecimiento destructivo con Compose:** `docker compose down -v` borra el volumen administrado
del proyecto seleccionado. Solo usarlo si se decidió perder esa BD de demostración, después de
comprobar nombre de proyecto y backups. No elimina las carpetas de bind mounts del host. No se
utiliza para validar persistencia ni se ejecutó durante esta fase.

## Acceso a archivos, demostración y zona horaria en Docker

| Archivo | Destino dentro del contenedor | Carpeta del host por defecto |
|---|---|---|
| Imágenes del servidor | `/app/imagenes` | `datos/imagenes/` |
| Comprobantes | `/app/comprobantes/<usuario>/<idReserva>.txt` | `datos/comprobantes/<usuario>/<idReserva>.txt` |
| Descargas y archivos de entrada del cliente | `/app/descargas` | `datos/descargas/` |

1. Copiar una **imagen de demostración** `.png`, `.jpg` o `.jpeg` en `datos/descargas/`, por ejemplo
   `demo.png`. Esta carpeta es visible en el cliente como `/app/descargas`; `C:\...` no es una ruta
   válida dentro de Linux. No se monta una carpeta personal adicional.
2. Registrarse e iniciar sesión. Elegir *Alta de modelo*, ingresar un nombre nuevo, descripción,
   precio, fecha futura en `dd-MM-yyyy`, stock positivo y responder `s` a la pregunta de imagen.
   Ingresar `/app/descargas/demo.png`.
3. Verificar el archivo asignado en `datos/imagenes/`. Puede tener un nombre distinto del original;
   comparar contenido o SHA256, no solamente el nombre.
4. Elegir *Consultar modelo* y aceptar descargar su imagen. Aparece en `datos/descargas/`.
5. Elegir *Solicitar reserva*, esperar los 30 segundos por defecto y consultar *Mis reservas*.
   Con disponibilidad, el estado pasa a Confirmada y aparece el TXT en la carpeta host del usuario.
6. Conservar una referencia de usuarios, modelo, reserva y archivos; parar/recrear como se indicó y
   comprobarlos otra vez. Esto comprueba persistencia sin borrar el volumen.

En PowerShell se puede inspeccionar desde Windows:

```powershell
Get-ChildItem ./datos/imagenes
Get-ChildItem ./datos/descargas
Get-ChildItem ./datos/comprobantes -Recurse -Filter *.txt | ForEach-Object { Get-Content -LiteralPath $_.FullName }
Get-FileHash ./datos/descargas/demo.png -Algorithm SHA256
```

Se omite `VOLUME` en los Dockerfiles: no selecciona una carpeta Windows y, sin montaje explícito,
puede crear volúmenes anónimos. Aquí los destinos de las variables coinciden con los bind mounts.
Los archivos sobreviven a stop/start y a eliminar/recrear contenedores mientras se conserven los
montajes. MySQL usa un volumen nombrado para sus archivos internos; no requiere acceso directo
desde el Explorador. Si varios clientes descargan a la misma carpeta, el último puede sobrescribir
un archivo de igual nombre. Se puede elegir otra carpeta host por cliente con `docker run` o con
un override de Compose, si se necesita independencia también en el almacenamiento.

Las imágenes SDK usadas incluyen los datos IANA para `America/Montevideo`. Cliente y servidor
reciben `TZ=America/Montevideo`: las fechas persistidas y transmitidas siguen en **UTC**, y las
vistas/comprobantes las convierten a hora local. Verificar tanto los datos de zona como su efecto:

```powershell
docker compose exec servidor sh -c 'test -f /usr/share/zoneinfo/America/Montevideo && date "+%Z %z"'
docker compose run --rm --no-deps --entrypoint sh cliente -c 'test -f /usr/share/zoneinfo/America/Montevideo && date "+%Z %z"'
```

La evidencia de aplicación debe comparar una fecha UTC de `reservas`/`actividades` con la mostrada
en *Mis reservas*/*Historial* y en el comprobante (UTC-03:00 para la prueba en Montevideo).
El comando `date` solo no prueba la conversión de .NET.

## Diagnóstico y límites del despliegue

- **MySQL unhealthy:** consultar sus logs y ejecutar la consulta de cuatro tablas indicada arriba.
  El esquema no se actualiza por cambiar el SQL en un volumen existente. Una contraseña distinta
  en `.env` tampoco cambia la cuenta ya creada en ese volumen.
- **Conexión rechazada:** revisar logs del servidor, red compartida, nombre `servidor` y puerto
  interno 8080. El cliente ofrece reintento. Desde host se utiliza el puerto publicado, que puede
  ser distinto del interno.
- **Cliente se cierra:** usar `docker run --rm -it` o `docker compose run --rm cliente` en terminal
  interactiva. No levantar clientes con `up -d` esperando disponer de teclados independientes.
- **Archivo no visible/permisos:** revisar destino del montaje y variable; Docker Desktop debe
  poder compartir esa carpeta del host. En Linux los archivos pueden pertenecer a root porque
  esta implementación conserva el usuario por defecto de la imagen SDK. No ampliar permisos a
  carpetas ajenas para solucionar un error.
- **Cierre:** exec ENTRYPOINT entrega SIGTERM al proceso .NET. Se preserva el cierre existente:
  hasta 5 s al aceptador, 5 s a sesiones y 3 s a resoluciones; hay rutas de reintento si el primer
  cierre queda incompleto. Se configura una gracia de **20 s** (manual y Compose), con margen
  sobre los 13 s del recorrido habitual de topes. Revisar logs y exit code: un bloqueo extremo
  puede excederla y terminar con SIGKILL. No garantiza conservar trabajo en curso ante terminación
  forzada ni garantiza generar todo comprobante si el disco falla.
- **Una instancia del servidor:** el candado global está en memoria. Varios clientes están
  soportados; varias réplicas del servidor sobre la misma BD requieren otro análisis.
- **Reproducibilidad:** las etiquetas `sdk:8.0` y `mysql:8.4` reciben actualizaciones.
  Un build nuevo necesita acceso a registros/NuGet.

La regresión exhaustiva de concurrencia, fallos de disco y recuperación de comprobantes
corresponde a la fase 6; no se presenta como realizada por esta guía.
