# Obligatorio 2: mejoras al sistema Edison

**Programación de Redes**, Ingeniería en Sistemas, Universidad ORT Uruguay

Grupo M6CD, octubre de 2026

**Repositorio:** [Edison en GitHub](https://github.com/ArqSis-PDR-2026-2/M6CD-ID-274754-328344-302420)

| Integrante | Número de estudiante |
|---|---|
| Sebastián Luciardi | 274754 |
| Juan Ferreiro | 328344 |
| Andrés Bustamante | 302420 |

## 1. Alcance de la entrega

Edison permite registrar usuarios, gestionar modelos de vehículos y realizar reservas. Esta entrega
conserva las funcionalidades de la primera parte y agrega las mejoras solicitadas en la letra:

| Requerimiento | Qué se incorporó |
|---|---|
| Sustituir Threads por Tasks con `async`/`await` | La comunicación, las consultas y la espera de las reservas se realizan de forma asíncrona. |
| Ejecutar Servidor y Cliente con Docker | Cada aplicación tiene su Dockerfile. Las imágenes y los comprobantes quedan accesibles desde el equipo. |
| Guardar la información en MySQL | Se conservan usuarios, modelos, reservas e historial después de reiniciar. Las imágenes se guardan como archivos. |
| Corregir las observaciones de la primera entrega | Se revisaron los bucles, la configuración y la transferencia de imágenes. |
| Cancelar la espera de una reserva y generar comprobantes | Cancelar una reserva pendiente interrumpe su espera mediante `CancellationToken`. Cada aprobación genera un archivo de comprobante. |

Se mantiene el protocolo propio de comunicación mediante streams. No se usan `Thread`,
`BinaryFormatter` ni herramientas de serialización como JSON.

Las instrucciones para iniciar, cerrar y actualizar la aplicación están en el [README](../README.md).
La [especificación del protocolo](protocolo.md) complementa este documento.

## 2. Correcciones de la primera entrega

Se conservaron las correcciones realizadas a partir de la devolución docente:

- Los bucles tienen una condición de finalización explícita.
- La configuración reúne los valores que dependen del entorno, como direcciones, puertos y carpetas.
  Los límites compartidos del protocolo permanecen definidos en el código.
- Las imágenes se transfieren por partes, sin cargar el archivo completo en memoria.

También se mejoró el manejo de errores y la experiencia de uso:

| Área | Mejora |
|---|---|
| Conexiones y sesiones | El cliente permite reintentar conexiones y los errores recuperables de la base de datos se informan sin cerrar la sesión. Los mensajes del servidor identifican al cliente y al usuario. |
| Validación de datos | Se controlan tamaños, precios, nombres, rutas de imágenes y datos recibidos para evitar operaciones inválidas y cierres inesperados. Se preservan tildes y eñes. |
| Menús del cliente | Se informa cuando no hay reservas cancelables y se conserva la descripción actual de un modelo si se deja vacía al modificarlo. |
| Reservas | La cancelación se guarda antes de detener la espera. Las fallas temporales al resolver una reserva se reintentan. |
| Cierre del servidor | Se coordinan las conexiones y las reservas en curso para reducir el riesgo de interrumpir operaciones. |
| Imágenes y comprobantes | Se contemplan errores de escritura, archivos incompletos y recuperación después de un cierre inesperado. Los usuarios antiguos con nombres problemáticos también pueden recibir comprobantes. |

La regla de stock de la primera entrega se mantiene: al modificarlo, el nuevo stock debe superar
la cantidad de reservas activas, incluidas las pendientes.

## 3. Principales cambios y su motivación

### 3.1 Ejecución asíncrona y cierre

En la primera entrega se creaban hilos para atender clientes y esperar reservas. Ahora se utilizan
Tasks con `async`/`await`, de modo que las esperas de red y de base de datos no mantengan un hilo
bloqueado. La espera de una reserva también puede cancelarse.

Se eligieron las operaciones asíncronas de .NET en lugar de envolver las operaciones anteriores
en `Task.Run`, porque eso habría mantenido los hilos bloqueados durante las esperas.

El servidor coordina las operaciones que modifican stock y reservas para que dos clientes no
aprueben la misma unidad disponible. Esa coordinación es un único `SemaphoreSlim(1, 1)`,
encapsulado en `CandadoGlobal`, que cada servicio toma con `await` y libera en `finally`. Se eligió
en lugar de `lock` porque C# no permite `await` dentro de un bloque `lock`, y alcanza para una sola
instancia del servidor.

Las únicas esperas con `Task.Delay` son el plazo de cada reserva, que es una espera cancelable por
token y no un temporizador, los reintentos de conexión con MySQL al arrancar y la pausa breve tras
una falla al aceptar conexiones. En ningún caso se usa como mecanismo de sincronización.

Al cerrar, el servidor deja de recibir clientes y espera las operaciones que ya estaban en curso,
con límites para evitar un cierre indefinido. En Docker se detiene con `docker stop`. En una
consola local puede utilizarse la orden `salir`.

El cierre es seguro cuando el servidor completa esa secuencia: por la orden `salir`, por Ctrl+C o
por `docker stop`. En ese caso se conservan todos los datos. Si el proceso muere sin completarla,
por ejemplo al cerrar la ventana de la consola, matar el proceso o cortarse la energía, el cierre
es inseguro. Como un proceso que muere no puede ejecutar nada, la detección ocurre en el arranque
siguiente: mientras corre, el servidor deja una marca de ejecución en la carpeta de comprobantes y
la retira al final del cierre seguro. Si al arrancar la marca sigue ahí, descarta usuarios,
modelos, reservas, historial, imágenes y comprobantes antes de aceptar clientes, primero la base en
una transacción y después los archivos. La variable `BORRAR_DATOS_TRAS_CIERRE_INSEGURO`, con valor
`true` por defecto, permite desactivar ese borrado y conservar los datos también tras un cierre
inseguro.

La marca no es un comprobante y se excluye del borrado de esa carpeta. Si falla la limpieza SQL,
la transacción revierte y la marca se conserva. Si SQL ya confirmó pero no se pueden borrar
imágenes o comprobantes, el arranque termina con error antes de aceptar clientes; los archivos
pendientes y la marca quedan para repetir la limpieza al iniciar otra vez. El mensaje de limpieza
completada se emite solo después de terminar ambas partes. No hay atomicidad entre base y disco.

El `finally` libera recursos también cuando falla la inicialización: por sí solo no acredita un
cierre seguro. La marca solo se retira después de iniciar el listener, recibir la salida ordenada
y terminar el cierre de clientes y resoluciones dentro de sus límites. Un error o cancelación
después de crearla la conserva, aunque todavía no se hayan aceptado clientes. Un error anterior a
su creación no agrega una marca; una marca previa se mantiene. Esto permite reintentar sin
reconstruirla manualmente, una vez resuelto el fallo técnico. Con `false` se mantiene la política
de conservación.

### 3.2 Configuración y persistencia

La configuración pasó de `App.config` a variables de entorno. Esto permite usar las mismas
aplicaciones dentro y fuera de Docker, cambiando direcciones, contraseñas y carpetas sin modificar
el código. Los valores inválidos se informan al iniciar.

Los datos que antes estaban en memoria ahora se guardan en MySQL. Se eligió MySqlConnector con
consultas SQL explícitas para conservar un acceso directo y asíncrono a la base. Esta parte está
separada de las reglas del sistema, para que estas no dependan de cómo se almacenan los datos.

Las operaciones relacionadas se guardan juntas: por ejemplo, aprobar una reserva también registra
su compra en el historial. Si falla el guardado, se revierten esos cambios. Las consultas utilizan
parámetros para incorporar los datos ingresados por el usuario.

Las fechas se guardan y se transmiten en UTC para calcular los plazos de forma consistente. El
cliente y los comprobantes las muestran en hora local. En Docker se utiliza la zona de Uruguay.

### 3.3 Imágenes de los modelos

Las imágenes permanecen como archivos y se conservan al reiniciar, igual que los modelos. Solo el
nombre vacío representa un modelo sin imagen. Si debería tener una imagen y no se puede acceder
a ella, la baja se rechaza.

Para eliminar un modelo, primero se aparta su imagen de forma recuperable y después se confirma la
baja en MySQL. Si la base falla, se intenta restaurar la imagen. Si la baja se confirmó pero no se
pudo terminar de borrar el archivo, se informa que queda una limpieza pendiente.

Al iniciar, el servidor compara los archivos con los modelos guardados: recupera bajas interrumpidas
y limpia archivos temporales o sin uso. Si encuentra un conflicto, conserva las copias y lo informa.
Se eligió esta solución para poder recuperar errores sin agregar otro sistema de almacenamiento.

Las carpetas de imágenes deben ser exclusivas de Edison, ya que la limpieza puede eliminar archivos
que no correspondan a ningún modelo. La base y los archivos deben respaldarse juntos.

### 3.4 Reservas y comprobantes

Cada reserva pendiente tiene una espera cancelable. Al cancelarla, primero se guarda el nuevo
estado y luego se interrumpe esa espera. Si el servidor se apaga, la reserva permanece pendiente.
Al volver a iniciar, se retoma con el tiempo restante. Si su plazo ya venció, se resuelve al arrancar.

Cuando una reserva se aprueba, se conservan el comprador, el nombre del modelo, el precio aprobado
y las fechas. Después se genera un comprobante TXT con esos datos y el identificador de la reserva.
Las fechas se muestran como `dd-MM-yyyy HH:mm:ss`, sin agregar el nombre de la zona horaria.

Los comprobantes nuevos tienen un nombre fácil de reconocer, con una numeración independiente
para cada comprador y modelo:

```text
Juancito - Model Y - 001.txt
Juancito - Model Y - 002.txt
María - Model Y - 001.txt
```

El comprador es el nombre de usuario registrado y el modelo es el nombre que tenía al aprobarse
la reserva. Otro modelo del mismo comprador comienza su propia numeración. No se distinguen
mayúsculas, pero sí tildes. Si un modelo se elimina y se crea otro con el mismo nombre, la secuencia
continúa. Los números de más de tres dígitos se muestran completos.

El número se guarda junto con la aprobación para evitar duplicados y se conserva aunque después
se cancele la reserva. En ese caso, el siguiente comprobante utiliza el número que sigue: no se
renumeran los anteriores ni se reutilizan números. El archivo registra que la aprobación ocurrió.
El estado actual de la reserva se consulta en **Mis reservas**.

Cambiar el precio o eliminar el modelo no altera los datos del comprobante. Las reservas rechazadas
o canceladas antes de aprobarse no generan un comprobante ni una compra en el historial.

Desde el cliente, la opción **Descargar comprobante** pide el archivo de una reserva propia que se
haya aprobado, mediante el comando 23 del protocolo. El servidor lo lee de su carpeta de
comprobantes y lo envía por partes, igual que una imagen. El cliente lo guarda en su carpeta de
descargas. El comprobante sigue guardado en el servidor, en la carpeta accesible desde el equipo.
Si todavía no se pudo escribir, la descarga se rechaza con un mensaje y se reintenta al reiniciar.

Cada usuario tiene su carpeta de comprobantes. Los nombres problemáticos se adaptan para poder
guardarlos en Windows y Linux. Si son demasiado largos, se acortan y se agrega el identificador
para distinguirlos. Los comprobantes antiguos conservan sus nombres originales con identificador.

Si falla la escritura, la reserva sigue aprobada. Al iniciar, el servidor intenta recuperar los
comprobantes faltantes con los datos originales, sin repetir la compra ni cambiar el stock.
También puede recuperar el de una aprobación cancelada posteriormente. Los archivos existentes
se conservan. Si su contenido difiere del esperado, se informa para revisarlo.

No se inventan datos para reservas antiguas que no tengan suficiente información histórica.
La recuperación dispone de cinco segundos por arranque, incluidos la consulta y los archivos.
Ordena los datos de aprobación por el ID único de reserva y recorre circularmente el conjunto:
empieza después del cursor guardado y vuelve al principio, como máximo una vuelta por ejecución.
Así también alcanza aprobaciones nuevas, aunque ordenen antes del cursor o se haya eliminado
la reserva que este identificaba. No depende del orden devuelto por SQL ni de fechas empatadas.

Después de terminar cada intento, guarda el ID en `.recuperacion-comprobantes`, dentro del
directorio de comprobantes. Escribe y vacía un temporal antes de reemplazar ese archivo en el
mismo directorio. Un proceso interrumpido antes del reemplazo puede repetir el último intento;
los comprobantes se publican sin sobrescribir. Un cursor inválido se informa y se reemplaza al
avanzar; un temporal no publicado no se usa como cursor. Un error de lectura o guardado detiene
la recuperación y se informa, pero el servidor puede seguir iniciando y atender clientes.

Si se interrumpe un comprobante después de avanzar con otros, el siguiente arranque lo intenta
primero con el presupuesto completo. Si un comprobante agota por sí solo ese presupuesto,
se espera su cancelación y limpieza, se guarda su ID y se cede el turno a los siguientes;
se lo vuelve a revisar en otra vuelta. Los errores individuales también se informan y ceden
el turno. El cursor representa intentos, no certifica que un comprobante esté resuelto para siempre.
Cada nuevo recorrido puede detectar archivos antiguos faltantes o alterados.

Guardar el avance tiene su propio límite cooperativo de un segundo, incluso después de agotar
el presupuesto o pedir el cierre. No quedan tareas de recuperación ejecutándose en segundo plano.
Un cierre normal conserva el cursor; un cierre forzado con datos conservados también permite
reanudarlo. Si corresponde borrar datos tras un cierre inseguro, la limpieza elimina el cursor
y su temporal, pero conserva la marca de ejecución hasta completar el ciclo. Una base vacía
reinicia el cursor. No se agregan tablas ni se modifican compras, estados, stock o numeraciones.

### 3.5 Actualización de la base de datos

Una instalación nueva prepara la base automáticamente. Una instalación con datos existentes
necesita aplicar las migraciones antes de iniciar la versión actualizada. No hace falta borrar
la base ni sus archivos.

El [README](../README.md#actualizar-el-código-y-las-migraciones) explica cómo detener el servidor,
respaldar los datos y ejecutar el comando general de migraciones. Este encuentra los archivos de
actualización, los aplica en orden y se detiene si alguno falla. Pueden volver a ejecutarse y
conservan la información anterior, incluidos los comprobantes históricos y los números ya usados.

### 3.6 Verificaciones realizadas

Se probaron operaciones habituales y situaciones de error en Windows y Linux, con MySQL en Docker:
registro e inicio de sesión, gestión de modelos e imágenes, reservas aprobadas, rechazadas y
canceladas, generación y recuperación de comprobantes, y conservación de datos después de
reiniciar o recrear contenedores.

También se verificaron operaciones simultáneas, fallas de la base, permisos de archivos, cierres
inesperados y migraciones repetidas. Para la numeración se comprobó que cada comprador y modelo
tuvieran su propia secuencia, sin duplicados, y que cancelar una reserva no reutilizara su número.

En la verificación del 24/10/2026 pasaron 50 casos en Windows y 46 en Linux, sin fallos. Cuatro casos
adicionales dependen de bloqueos exclusivos de Windows y no aplican a Linux. La compilación Release
finalizó sin errores ni advertencias. Las pruebas usaron datos y contenedores aislados.

El 25/10/2026, después de esa verificación, se reescribió en `ResolutorDeReservas` la limpieza de
las esperas terminadas, reemplazando `ContinueWith` por `await`. Ese cambio se revisó por lectura
y no cuenta con una nueva corrida completa de la batería.

Estas pruebas cubren los cambios descritos. No equivalen a una regresión exhaustiva de todo el
sistema. No se simularon averías físicas, un disco físicamente lleno ni la pérdida de respuesta de
la base justo al confirmar una operación.

## 4. Docker

Servidor y Cliente tienen Dockerfiles separados, cada uno con una sola etapa de .NET SDK 8,
siguiendo el enfoque del curso y la restricción de no utilizar multistage. Esto permite construir
y ejecutar las aplicaciones sin instalar .NET en el equipo. La contrapartida es que las imágenes
ocupan más espacio al conservar el SDK.

MySQL se ejecuta en otro contenedor. El cliente se conecta al servidor y este a la base mediante
la red de Docker. Solo el servidor necesita publicar un puerto para recibir clientes desde el equipo.

La base utiliza un volumen para conservar sus datos. Las imágenes, los comprobantes y las descargas
se guardan en carpetas accesibles desde el equipo. Con la configuración habitual de Compose:

| Archivos | Ubicación en el equipo |
|---|---|
| Imágenes de modelos | `datos/imagenes/` |
| Comprobantes | `datos/comprobantes/<usuario>/` |
| Imágenes y comprobantes descargados por el cliente | `datos/descargas/` |

Para subir una imagen desde un cliente en Docker, puede colocarse en `datos/descargas/` e ingresar
su ruta dentro del contenedor, por ejemplo `/app/descargas/auto.png`. Las descargas de igual nombre
pueden sobrescribirse si varios clientes comparten esa carpeta.

**Cliente en otra computadora.** El servidor publica el puerto 8080 en la máquina anfitriona, así
que un cliente en otro equipo de la misma red solo necesita la IP de esa máquina, la que muestra
`ipconfig` y no la interna del contenedor, y que su firewall permita el puerto. Con .NET, definir
`SERVIDOR_HOST` con esa IP y ejecutar `dotnet run --project Cliente`. Con Docker, construir la
imagen del cliente en ese equipo y ejecutarla con `-e SERVIDOR_HOST=<IP>` y `-e SERVIDOR_PUERTO=8080`
en la red por defecto de Docker. El README muestra los comandos.

Docker Compose reúne la configuración y facilita el inicio. Su uso se explica en el README.
La alternativa sin Compose se conserva a continuación para documentar también esa forma de
ejecución solicitada en la entrega.

### Ejecución con Docker sin Compose

Estos pasos son para una demostración independiente, desde PowerShell en la raíz del repositorio,
con Docker Desktop en modo Linux. Utilizan nombres propios y `datos/docker-manual/`, separada de
las carpetas habituales. Las contraseñas y la cadena de conexión se escriben una sola vez en un
archivo de entorno de la demostración, `datos/docker-manual/edison.env`, que no se versiona y que
los contenedores reciben con `--env-file`, en lugar de pasarlas en cada `docker run`. Los valores
de ejemplo son públicos. Si ya existen recursos con estos nombres, reutilizarlos solo si pertenecen a esta instalación.

Preparar las carpetas, la red y la base:

```powershell
$EdisonRaiz = (Get-Location).Path
$EdisonDatos = Join-Path $EdisonRaiz 'datos/docker-manual'
$EdisonPuertoHost = 8080
New-Item -ItemType Directory -Force -Path "$EdisonDatos/imagenes","$EdisonDatos/comprobantes","$EdisonDatos/descargas" | Out-Null
@'
MYSQL_ROOT_PASSWORD=raiz_demo
MYSQL_PASSWORD=edison_demo
MYSQL_CADENA_CONEXION=Server=mysql;Port=3306;Database=edison;User=edison;Password=edison_demo;CharSet=utf8mb4
'@ | Set-Content -Encoding ascii "$EdisonDatos/edison.env"
docker network create edison-manual-red
docker volume create edison-manual-datos
docker run -d --name edison-manual-mysql --network edison-manual-red --network-alias mysql `
  --env-file "$EdisonDatos/edison.env" -e MYSQL_DATABASE=edison -e MYSQL_USER=edison `
  --mount 'type=volume,source=edison-manual-datos,target=/var/lib/mysql' `
  --mount "type=bind,source=$EdisonRaiz/db/init.sql,target=/docker-entrypoint-initdb.d/init.sql,readonly" `
  mysql:8.4
```

Esperar a que MySQL termine de iniciar. El siguiente comando debe finalizar sin errores. Si aún
está iniciando, esperar unos segundos y repetirlo antes de continuar:

```powershell
docker exec edison-manual-mysql sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -u "$MYSQL_USER" edison -e "SELECT numero_comprobante FROM reservas LIMIT 0; SELECT ultimo_numero FROM secuencias_comprobantes LIMIT 0;"'
```

Construir e iniciar el servidor. Si el puerto 8080 ya está ocupado, cambiar `$EdisonPuertoHost`
antes de ejecutar este bloque:

```powershell
docker build -f Servidor/Dockerfile -t edison-servidor:local .
docker run -d --name edison-manual-servidor --network edison-manual-red --network-alias servidor `
  --stop-timeout 20 -p "${EdisonPuertoHost}:8080" `
  -e SERVIDOR_IP_ESCUCHA=0.0.0.0 -e SERVIDOR_PUERTO=8080 `
  --env-file "$EdisonDatos/edison.env" `
  -e DIRECTORIO_IMAGENES=/app/imagenes -e DIRECTORIO_COMPROBANTES=/app/comprobantes `
  -e PLAZO_RESERVA_SEGUNDOS=30 -e TZ=America/Montevideo `
  --mount "type=bind,source=$EdisonDatos/imagenes,target=/app/imagenes" `
  --mount "type=bind,source=$EdisonDatos/comprobantes,target=/app/comprobantes" `
  edison-servidor:local
docker logs edison-manual-servidor
```

Cuando el registro muestre `Servidor escuchando en 0.0.0.0:8080`, construir y abrir el cliente:

```powershell
docker build -f Cliente/Dockerfile -t edison-cliente:local .
docker run --rm -it --network edison-manual-red `
  -e SERVIDOR_HOST=servidor -e SERVIDOR_PUERTO=8080 `
  -e DIRECTORIO_DESCARGAS=/app/descargas -e TZ=America/Montevideo `
  --mount "type=bind,source=$EdisonDatos/descargas,target=/app/descargas" `
  edison-cliente:local
```

Para abrir otro cliente, usar otra terminal en la raíz, definir allí `$EdisonDatos` con la misma
ruta y repetir el comando `docker run` del cliente. En esta alternativa los archivos quedan bajo
`datos/docker-manual/`.

Para cerrar, salir de los clientes y ejecutar `docker stop -t 20 edison-manual-servidor` y
`docker stop -t 30 edison-manual-mysql`. Para volver a usarlos, iniciar primero MySQL con
`docker start edison-manual-mysql`, repetir la comprobación de disponibilidad y luego ejecutar
`docker start edison-manual-servidor`.

Al actualizar esta instalación, seguir el orden del README y aplicar las migraciones con
`.\db\Aplicar-Migraciones.ps1 -Contenedor edison-manual-mysql`. Después, reconstruir las imágenes
y recrear las aplicaciones usando la misma base y las mismas carpetas. Conservar el volumen:
eliminar un contenedor no elimina sus datos guardados allí. Un volumen tampoco sustituye un backup.

## 5. Supuestos y decisiones de uso

- Se utiliza una sola instancia del servidor. La coordinación de operaciones está pensada para ese caso.
- Las reservas pendientes se retoman después de un reinicio. Cancelar una reserva confirmada libera
  la unidad y conserva su comprobante y número.
- Los nombres de usuario tienen entre 3 y 20 caracteres y aceptan letras, números, espacios,
  puntos, guiones y guiones bajos. Empiezan y terminan con letra o número y evitan los nombres
  reservados de Windows. Los nombres no distinguen mayúsculas, pero sí tildes.
- Los nombres de modelo tienen entre 2 y 60 caracteres y admiten cualquier carácter salvo `#`.
  Tampoco distinguen mayúsculas, pero sí tildes.
- El plazo habitual de una reserva es de 30 segundos y puede configurarse entre un segundo y un día.
- Los precios se redondean a enteros y su máximo es 9.999.999.999.
- Se conceden 20 segundos para detener el servidor en Docker y permitir su cierre coordinado.
- Las carpetas de datos son exclusivas de Edison. Un cierre seguro (`salir`, Ctrl+C, `docker stop`)
  conserva datos, imágenes y comprobantes. Un cierre inseguro, como cerrar la ventana o matar el
  proceso, hace que el arranque siguiente descarte todo, salvo que `BORRAR_DATOS_TRAS_CIERRE_INSEGURO`
  sea `false`.
- Un mismo usuario puede tener sesión iniciada desde varios clientes a la vez. Cada conexión admite
  una sola sesión y el candado global serializa las operaciones, así que no se bloquea el segundo
  inicio de sesión. El servidor identifica cada acción por número de conexión y usuario.
- Los contenedores ejecutan las aplicaciones con el usuario por defecto de la imagen del SDK, que
  es root. Agregar un usuario sin privilegios exigiría alinear permisos con las carpetas montadas
  desde el equipo en Windows y Linux, y quedó fuera del alcance de esta entrega.

## 6. Errores conocidos y limitaciones

- Si MySQL sigue caído cuando se agotan los cinco intentos de resolver una reserva, separados por
  diez segundos, esta queda pendiente hasta que se reinicie el servidor.
- La base y los archivos no se guardan como una única operación. Un problema permanente de disco
  o permisos puede impedir completar la limpieza de imágenes o recuperar comprobantes. Se informa
  el problema y puede requerirse restaurar un backup o intervenir manualmente.
- Las reservas antiguas sin precio o fecha de aprobación no permiten reconstruir un comprobante
  fiel. La consulta sigue cargando el historial completo: si ella sola agota siempre el presupuesto,
  el cursor de archivos no permite avanzar. Los límites son cooperativos; una operación de disco
  que no responde ni admite cancelación puede demorarlos. Un fallo permanente de lectura o
  guardado del cursor requiere restablecer el almacenamiento para conservar el avance.
- Al subir una imagen, la propiedad y existencia del modelo se comprueban después de recibirla.
  Por eso puede transferirse un archivo que luego se rechaza y se elimina.

## 7. Declaración de uso de IA

Las herramientas se utilizaron para acortar tiempos y cumplir con los plazos establecidos. En todos
los casos fueron un apoyo: generación de ideas, borradores iniciales, análisis de código y corrección
de estilo. El diseño, las decisiones y la verificación final son responsabilidad del equipo, que está
en condiciones de explicar y defender cada parte del trabajo.
