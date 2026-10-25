# Edison: modelos y reservas de vehículos

Trabajo de Programación de Redes de la Universidad ORT Uruguay (2026). Edison permite registrar
usuarios, gestionar modelos de vehículos y realizar reservas. Incluye una aplicación Servidor y
una aplicación Cliente; las reservas aprobadas generan un comprobante.

## Estructura de la solución

| Carpeta | Contenido |
|---|---|
| `Servidor/` | Gestión de usuarios, modelos, reservas y comprobantes |
| `Cliente/` | Aplicación de consola para utilizar el sistema |
| `Common/` | Código compartido entre Cliente y Servidor |
| `db/` | Preparación y actualización de la base de datos |
| `docs/` | Documentación del trabajo, protocolo y diagramas |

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

Espera unos segundos y abre un cliente:

```powershell
docker compose run --rm --build cliente
```

Para utilizar varios clientes a la vez, repite el último comando en otra terminal.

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
- Servidor ejecutado localmente: escribir `salir` en su consola.
- Aplicación completa con Docker: ejecutar `docker compose stop`.

## Documentación

- [Documento de la entrega 2](docs/Obligatorio2-Edison.pdf) (PDF) y su [fuente editable](docs/Obligatorio2-Edison.docx) (Word).
- [Notas de trabajo de la entrega 2](docs/obligatorio-2.md).
- [Especificación del protocolo](docs/protocolo.md).
- [Diagramas PlantUML](docs/uml/).
