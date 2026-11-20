# Edison — Obligatorio 3: ejecutables para Windows

Los siete módulos compilados en Release para Windows x64, autocontenidos: la máquina no necesita
.NET instalado. MySQL y RabbitMQ corren en Docker, así que hace falta **Docker Desktop** abierto.

| Carpeta | Módulo | Dónde atiende |
|---|---|---|
| `Servidor` | Servidor principal | TCP 8080 (cliente de consola), gRPC 5001, webhook de pagos 5002 |
| `Cliente` | Cliente de consola (el de las entregas 1 y 2) | — |
| `ServidorDePagos` | Servidor de gestión de pagos (REST) | http://localhost:8082 |
| `ServidorWebDeVentas` | Servidor web de ventas y cliente web | http://localhost:8081 |
| `ServidorDeEstadisticas` | Servidor de estadísticas (gRPC) | http://localhost:5003 |
| `ServidorDeComprobantes` | Servidor de comprobantes de venta | — (consume de RabbitMQ) |
| `ClienteAdministrativo` | Cliente administrativo | — |

La configuración de todos está en `edison.env`. `Iniciar.ps1` la lee y le pasa a cada aplicación
sus variables. Son las mismas que usa el `docker-compose.yml` del repositorio, con valores para
correr todo en esta máquina.

## Antes de empezar

Windows marca los archivos descargados en un zip. Desde la carpeta descomprimida, en PowerShell:

```powershell
Get-ChildItem -Recurse | Unblock-File
```

Si PowerShell no deja ejecutar scripts, habilítalo solo para esa consola:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
```

Los puertos son los mismos del `docker compose` del repositorio: si está levantado, detenlo antes
con `docker compose stop`.

## Ejecutar

1. MySQL y RabbitMQ (la primera vez descarga las imágenes y crea las bases):

   ```powershell
   .\Iniciar.ps1 Infraestructura
   ```

2. Opcional, los datos de prueba (usuarios `juan`, `ana` y `sofia`, clave `clave123`), solo sobre
   una base recién creada:

   ```powershell
   .\db\Cargar-Datos-De-Prueba.ps1 -Contenedor edison-release-mysql
   ```

3. Los cinco servidores, cada uno en su ventana:

   ```powershell
   .\Iniciar.ps1 Servidores
   ```

4. Los clientes, cada uno en su ventana (se pueden abrir varios):

   ```powershell
   .\Iniciar.ps1 Cliente
   .\Iniciar.ps1 ClienteAdministrativo
   ```

   El cliente web se abre en el navegador: <http://localhost:8081>.

Para abrir una aplicación sola: `.\Iniciar.ps1 <Carpeta>`, por ejemplo
`.\Iniciar.ps1 ServidorDePagos`. Con `-EnEstaVentana` se ejecuta en la consola actual.

Cada aplicación usa su carpeta como directorio de trabajo: ahí quedan las imágenes y los
comprobantes del servidor principal, los comprobantes de venta y las descargas del cliente.

## Detener

- Las aplicaciones se cierran desde su ventana: el servidor principal escribiendo `salir` (o con
  Ctrl+C) y los demás servidores con Ctrl+C.
- La infraestructura: `docker stop edison-release-mysql edison-release-rabbitmq`. Los datos quedan
  en los volúmenes del mismo nombre. Para empezar de cero:
  `docker rm -f edison-release-mysql edison-release-rabbitmq` y
  `docker volume rm edison-release-mysql edison-release-rabbitmq`.

## Configuración

`edison.env` tiene una variable por línea. `CLAVE=valor` vale para todas las aplicaciones y
`Aplicacion.CLAVE=valor` solo para esa. Los secretos (`WEBHOOK_SECRETO`, `JWT_CLAVE`,
`RABBITMQ_CLAVE`, `ADMIN_TOKEN`) tienen que ser iguales en las aplicaciones que los comparten, por
eso están una sola vez. Los valores son de demostración: cámbialos antes de usarlo fuera de la
demo. Si cambias la clave de MySQL o de RabbitMQ después de crear la infraestructura, borra los
contenedores y sus volúmenes para que se vuelvan a crear con la clave nueva.
