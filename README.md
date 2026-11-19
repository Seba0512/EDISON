# Edison: modelos y reservas de vehículos

Trabajo de Programación de Redes de la Universidad ORT Uruguay (2026). Edison permite registrar
usuarios, gestionar modelos de vehículos y realizar reservas. Incluye una aplicación Servidor y
una aplicación Cliente. Las reservas aprobadas generan un comprobante.

## Estructura de la solución

| Carpeta | Contenido |
|---|---|
| `Servidor/` | Gestión de usuarios, modelos, reservas y comprobantes |
| `Cliente/` | Aplicación de consola para utilizar el sistema |
| `Common/` | Código compartido entre Cliente y Servidor |
| `db/` | Preparación y actualización de la base de datos |
| `docs/` | Documentación del trabajo y protocolo |

## Requisitos

- Docker Desktop iniciado, con contenedores Linux.
- SDK .NET 8.0 para ejecutar las aplicaciones desde Rider o con `dotnet`.
- Git para actualizar el código.
- PowerShell para los comandos de esta guía, ejecutados desde la raíz del repositorio.

Elige una forma de ejecución y sigue usando la que ya tienes configurada.

## Levantar la aplicación con Docker

Si ya utilizabas una versión anterior, sigue primero la sección de actualización.

**La primera vez**, si todavía no tienes un archivo `.env`, créalo:

```powershell
Copy-Item .env.example .env
```

Revisa las contraseñas de ese archivo siguiendo sus comentarios. Después, inicia la base de datos
y el servidor:

```powershell
docker compose up -d --build
```

Para seguir el registro del servidor mientras corre:

```powershell
docker compose logs -f servidor
```

Cuando muestre `Servidor escuchando en 0.0.0.0:8080`, abre un cliente:

```powershell
docker compose run --rm --no-deps --build cliente
```

Para utilizar varios clientes a la vez, repite el último comando en otra terminal.

### Cliente fuera de Docker

Con el servidor corriendo en Compose, el cliente también puede ejecutarse directamente en Windows
y conectarse al contenedor, porque el servidor publica el puerto 8080 en la máquina. Hay dos
formas:

```powershell
dotnet run --project Cliente
```

o, con los ejecutables del zip `Edison-Obligatorio2-Release.zip` del release, sin compilar ni
instalar .NET:

```powershell
.\Cliente\Cliente.exe
```

El cliente lee dos variables de entorno. `SERVIDOR_HOST` es la IP o el nombre de la máquina donde
corre el contenedor del servidor, `127.0.0.1` por defecto, que sirve cuando es la misma máquina.
`SERVIDOR_PUERTO` es el puerto publicado, 8080 por defecto, que coincide con `EDISON_PUERTO_HOST`
del archivo `.env`. Si cambias alguno, defínelos antes de ejecutar el cliente:

```powershell
$env:SERVIDOR_HOST = '127.0.0.1'
$env:SERVIDOR_PUERTO = '8080'
dotnet run --project Cliente
```

Las imágenes y los comprobantes descargados quedan en la carpeta `descargas` del cliente, o en la
que indique `DIRECTORIO_DESCARGAS`.

### Cliente en otra computadora

El servidor publica el puerto 8080 en la máquina que lo ejecuta. En esa máquina, obtén su IP con
`ipconfig` y permite el puerto 8080 en el firewall. En la otra computadora, dentro de la misma red,
apunta el cliente a esa IP en lugar de `servidor` o `127.0.0.1`.

Con .NET instalado:

```powershell
$env:SERVIDOR_HOST = '192.168.1.20'   # IP de la máquina del servidor
dotnet run --project Cliente
```

Con Docker, construye la imagen del cliente en esa computadora y ejecútala en la red por defecto:

```powershell
docker build -f Cliente/Dockerfile -t edison-cliente:local .
docker run --rm -it -e SERVIDOR_HOST=192.168.1.20 -e SERVIDOR_PUERTO=8080 edison-cliente:local
```

## Ejecutar desde Rider o con .NET

Esta opción utiliza el contenedor de base de datos `edison-mysql`.

**Solo si aún no lo tienes**, créalo una vez:

```powershell
docker run -d --name edison-mysql -p 3306:3306 `
  -e MYSQL_ROOT_PASSWORD=root -e MYSQL_DATABASE=edison `
  -e MYSQL_USER=edison -e MYSQL_PASSWORD=edison `
  -v edison-mysql:/var/lib/mysql `
  -v "${PWD}/db/init.sql:/docker-entrypoint-initdb.d/init.sql:ro" `
  mysql:8.4
```

Si ya existe y está detenido, inícialo con `docker start edison-mysql`. Espera a que termine de iniciar.

Las credenciales `root` y `edison` de ese comando son solo para desarrollo local y coinciden con la
cadena de conexión por defecto del servidor. Para usar otras, define `MYSQL_CADENA_CONEXION` en la
terminal antes de ejecutar el servidor.

Con MySQL iniciado y las migraciones actualizadas, ejecuta el servidor:

```powershell
dotnet run --project Servidor
```

En otra terminal, ejecuta el cliente:

```powershell
dotnet run --project Cliente
```

También puedes iniciar cada proyecto desde Rider, primero Servidor y después Cliente.

## Actualizar el código y las migraciones

1. Cierra los clientes y detén el servidor. Con Compose, usa `docker compose stop servidor`.
2. Mantén MySQL encendido y respalda la base de datos.
3. Con tus cambios locales guardados en Git, actualiza la rama que vas a utilizar:

   ```powershell
   git pull --ff-only
   ```

4. Aplica las migraciones con el comando correspondiente a tu instalación.

   Si utilizas `edison-mysql`:

   ```powershell
   .\db\Aplicar-Migraciones.ps1
   ```

   Si utilizas Docker Compose:

   ```powershell
   .\db\Aplicar-Migraciones.ps1 -Compose
   ```

5. Cuando aparezca `Migraciones completadas`, vuelve a iniciar Servidor y Cliente con los comandos
   de la opción que utilizas. En Docker, `--build` incorpora los cambios del código.

El comando aplica todas las migraciones disponibles. Si informa un error, resuélvelo antes de
iniciar el servidor.

## Cerrar la aplicación

- Cliente: elegir **Salir** en el menú.
- Servidor ejecutado localmente: escribir `salir` en su consola o presionar Ctrl+C. Es un cierre
  seguro y conserva todos los datos.
- Aplicación completa con Docker: ejecutar `docker compose stop`. También es un cierre seguro.
- Cerrar la ventana del servidor, matar el proceso o cortar la energía es un cierre inseguro: el
  próximo arranque lo informa y conserva los datos. Para descartar usuarios, modelos, reservas,
  historial, imágenes y comprobantes en ese caso, define `BORRAR_DATOS_TRAS_CIERRE_INSEGURO=true` en
  la terminal o, con Docker, en el archivo `.env`.

La marca `.servidor-en-ejecucion`, en la carpeta de comprobantes, se retira únicamente después de
una ejecución y un cierre completos. Si falla la limpieza tras un cierre inseguro, el servidor no acepta clientes y
conserva esa marca para reintentar en el próximo arranque. La limpieza de comprobantes no la borra.
Si MySQL ya confirmó el borrado pero quedan archivos sin eliminar, la base permanece vacía y el
siguiente arranque repite la limpieza. No hay una transacción conjunta entre MySQL y los archivos.
Un fallo o cancelación durante la inicialización, después de crear la marca, también la conserva.
Si ocurre antes de crearla, no se crea una nueva. El valor predeterminado de borrado es `false`: con las ventas, los pagos y las estadísticas en otras
bases, borrar solo la del servidor principal dejaría a los demás servicios con datos huérfanos.

Las pruebas locales se ejecutan con `dotnet run --project Servidor.Tests -c Release`.
Para ejecutar solamente las de progreso de comprobantes, usa
`dotnet run --project Servidor.Tests -c Release -- --progreso`.

Al arrancar, los comprobantes se revisan durante cinco segundos, incluidos la consulta y los
archivos. El archivo auxiliar `.recuperacion-comprobantes`, en la carpeta de comprobantes, guarda
el último intento terminado para continuar por ID en el próximo arranque y volver al principio
al llegar al final. Los existentes se conservan y las diferencias se informan. Un intento
interrumpido recibe el presupuesto completo después. Si él solo lo agota, cede el turno hasta
otra vuelta. Guardar el cursor tiene un límite cooperativo adicional de un segundo. Si ese estado
no puede leerse o guardarse, se informa y se detiene la recuperación, sin impedir atender clientes.
La limpieza por cierre inseguro elimina también este cursor, conservando la marca de ejecución.

## Ejecutables del release

El zip `Edison-Obligatorio2-Release.zip` del release es un extra: trae Servidor y Cliente
compilados para Windows x64, autocontenidos, junto con la carpeta `db` y este README. No
requiere .NET instalado, solo Docker Desktop para la base de datos. Las secciones de esta guía
que usan Compose o los Dockerfile requieren el código fuente, disponible en el adjunto
"Source code" del mismo release.

Desde la carpeta donde se descomprimió el zip:

1. Levanta MySQL con el comando `docker run` de la sección "Ejecutar desde Rider o con .NET".
   Usa el `db\init.sql` incluido.
2. Inicia el servidor con `.\Servidor\Servidor.exe`. Escucha en el puerto 8080 y crea las
   carpetas `imagenes` y `comprobantes` donde se ejecuta.
3. En otra terminal, inicia el cliente con `.\Cliente\Cliente.exe`. Las variables
   `SERVIDOR_HOST` y `SERVIDOR_PUERTO` funcionan como en "Cliente fuera de Docker".

El cierre del servidor se explica en "Cerrar la aplicación".

## Documentación

- [Documento de la entrega 2](docs/Obligatorio2-Edison.pdf) (PDF) y su [fuente editable](docs/Obligatorio2-Edison.docx) (Word).
- [Especificación del protocolo](docs/protocolo.md).
