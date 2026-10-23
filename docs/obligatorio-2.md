# Obligatorio 2: Upgrade al sistema Edison

**Programación de Redes**, Ingeniería en Sistemas, Universidad ORT Uruguay
Grupo M6CD, octubre de 2026

**Repositorio:** https://github.com/ArqSis-PDR-2026-2/M6CD-ID-274754-328344-302420

| Integrante | Número de estudiante |
|---|---|
| Sebastián Luciardi | 274754 |
| Juan *(completar apellido)* | 328344 |
| Andrés Bustamante | 302420 |

---

## Índice

1. Alcance de la entrega
2. Correcciones de la entrega 1 (requerimiento 4)
3. Modificaciones al código y su motivación
4. Docker
5. Supuestos
6. Errores conocidos
7. Declaración de uso de IA

Anexos en el repositorio:

- `README.md`: guía de ejecución y variables de entorno.
- `docs/protocolo.md`: especificación del protocolo.
- `docs/uml/`: diagramas en PlantUML y PNG.

## 1. Alcance de la entrega

Los requerimientos funcionales son los de la entrega 1 (CR1 a CR10 y SR1 a SR4), más el
requerimiento 5. Sobre ese sistema, esta entrega incorpora:

| Punto de la letra | Estado | Dónde |
|---|---|---|
| 1. Migrar de Threads a Tasks con async/await | Completo: sin `Thread`; espera de reservas, red y consultas SQL asíncronas | Sección 3.1 |
| 2. Dockerizar servidor y cliente; configuración apta para contenedores; acceso desde el host a imágenes y comprobantes | Configuración por variables de entorno: completa. Dockerfiles y guía: sección 4 | Secciones 3.3 y 4 |
| 3. Persistir en MySQL (en Docker) todo salvo las imágenes | Completo: usuarios, modelos, reservas e historial | Sección 3.4 |
| 4. Mejoras pedidas en la devolución de la entrega 1 | Completo | Sección 2 |
| 5. Cancelar el mecanismo de una reserva pendiente (CancellationToken) y generar un comprobante por cada reserva aprobada | Completo | Sección 3.5 |

Las restricciones de la evaluación siguen cumpliéndose: no se usan `Thread` ni BinaryFormatter, ni
ningún parser existente (JSON u otro) para serializar. Toda la información viaja por streams, con el
protocolo propio descrito en `docs/protocolo.md`.

## 2. Correcciones de la entrega 1 (requerimiento 4)

### 2.1 Observaciones de la devolución

Se resolvieron en la rama `fix/feedback-primera-entrega`, integrada a `develop` en el merge `8d55c32`.

| Observación de los docentes | Cómo se resolvió | Commits |
|---|---|---|
| Uso de `while (true)` en los bucles | El servidor (aceptador, sesión, consola) y el cliente (menús y lecturas) cortan sus bucles con una variable o una condición explícita. Ningún bucle depende de un `break` dentro de un `while (true)` | `d6dd64b`, `68289d8` |
| El App.config tenía valores que no dependen del entorno | Solo quedaron como configuración IP, puerto y carpetas. Los límites del protocolo pasaron a `Common/Limites`, porque cliente y servidor tienen que coincidir. El backlog y la espera máxima del cierre pasaron a ser constantes con nombre. En esta entrega, además, el App.config se reemplazó por variables de entorno (sección 3.3) | `709ab25`, `e768f8c`, `95f6143` |
| Las imágenes se cargaban enteras en memoria y viajaban dentro de una sola trama | `Common/TransferenciaPorPartes`: la trama anuncia nombre y largo, y el archivo sigue crudo por el stream en partes de 32 KiB, escritas o leídas directo del disco. CMD 15 pasó a dos pasos (anuncio → OK → partes → respuesta final) y CMD 16 responde con el anuncio seguido de las partes. Como DATOS ya no transporta archivos, su máximo bajó de ~10 MB a 1 MiB | `fbdc2f8` |

### 2.2 Robustez de datos, sesiones y cierre

La migración conserva las correcciones docentes y agrega manejo de errores de MySQL, cancelación
persistente y cierre coordinado. La tabla resume los cambios verificados con MySQL en Docker:

| Problema | Corrección | Commits |
|---|---|---|
| Al pasar a MySQL volvió a aparecer un bucle sin condición de corte (`for (int intento = 1; ; intento++)`, en los reintentos de conexión), justo lo que había marcado la devolución | El bucle sigue mientras la base no responda. El último intento deja pasar la excepción, así que siempre termina | `24f6adf` |
| Un error de MySQL durante una solicitud terminaba en `IN`: el servidor cortaba la conexión y el cliente se cerraba | `EjecutorDeComandos` atrapa `DbException`, responde `ER` y la sesión sigue. Si la base no registra una imagen subida, el archivo recién recibido se borra | `d7dd926`, `7c8ed2d` |
| Al cancelar, la espera de la reserva se cortaba antes de guardar el estado: si el UPDATE fallaba, la reserva quedaba Pendiente y sin nada que la resolviera | La espera se cancela recién después de persistir la cancelación | `5f77130` |
| El cierre del servidor no esperaba a las reservas que se estaban confirmando, y podía cortar un comprobante a medias | `ResolutorDeReservas` sigue sus Tasks y el cierre las espera, con un tope de 3 s | `4f2cca1`, `5017b87` |
| El cliente usaba solo la primera dirección del host: con `localhost` en Windows elegía `::1` y el servidor, que escucha en IPv4, rechazaba la conexión | Socket dual y `ConnectAsync(host, puerto)`, que prueba todas las direcciones. También se ofrece reintentar cuando el nombre todavía no resuelve (contenedor del servidor aún no creado) | `e59949a`, `adc688b` |
| El log del servidor mostraba `Task -` en todas las líneas, porque `Task.CurrentId` es nulo en métodos async, y no se distinguía a cada cliente | Cada línea identifica la conexión y el usuario: `[Cliente 2 \| ana]` | `e7f1435` |
| Un nombre de usuario como `a/b` se podía registrar, pero sus reservas aprobadas nunca generaban comprobante | El registro solo acepta letras, números, espacios, `.`, `-` y `_`, empezando y terminando con letra o número (validado en dominio y cliente) | `1dc8401`, `90005b1`, `728a2ea` |
| El historial se guardaba sin tildes, y la base no tomaba la colación del script cuando la creaba la imagen de MySQL | Textos con tildes y `ALTER DATABASE` en `init.sql` | `18941e1`, `9c9e0f7` |

### 2.3 Validación del protocolo, archivos y consola

El protocolo valida tamaños, números, texto y anuncios de archivos antes de utilizarlos. El servidor
mantiene las sesiones ante errores recuperables y el cliente permite reintentar operaciones. Las
siguientes correcciones se probaron contra el servidor con MySQL y el cliente por entrada estándar.

| Área | Problema | Corrección | Commits |
|---|---|---|---|
| Protocolo | Una lista con una cantidad enorme desbordaba la validación (`int`) y terminaba en una excepción no controlada | Cálculo en `long` | `343ce9f` |
| Protocolo | `"1,5"` se leía como 15: el parser aceptaba separador de miles | Solo signo y punto decimal | `db8e7bb` |
| Protocolo | Se podía subir un archivo de 0 bytes como imagen | El largo tiene que ser mayor a cero, en cliente y servidor | `b9560f1` |
| Protocolo | Un corte a mitad de trama se trataba como dato inválido: el servidor respondía `ER` sobre una conexión muerta y el cliente decía "error de protocolo" | `TramaTruncadaException` pasa a ser una `IOException` (corte de conexión) | `56b5858` |
| Archivos | Una falla de disco en la última parte de un archivo aparecía recién al cerrarlo, sin envolver, y cortaba una conexión que estaba sincronizada | Los archivos recibidos se escriben sin buffer | `d0749ef` |
| Protocolo | Un texto con medio carácter (un surrogate suelto) tiraba una excepción de .NET sin manejar | Se informa como error de protocolo; además el borrado de la clave elimina el carácter completo | `3253cbd`, `5b5a348` |
| Cliente | El nombre anunciado de una imagen se validaba después de descargarla | Se valida con el anuncio | `34d9940` |
| Servidor | Un plazo de reserva enorme hacía fallar todas las esperas, y una cadena de conexión mal formada daba una excepción de .NET | Plazo entre 1 s y un día; cadena validada al arrancar, como configuración inválida | `338a26e` |
| Servidor | Ctrl+C o `docker stop` mientras se esperaba a MySQL, o una carpeta sin permisos, tiraban el proceso con una excepción | `Main` los maneja con un mensaje claro | `3388f5a` |
| Servidor | Un error al incorporar un cliente mataba al aceptador; un `Accept` que fallaba siempre giraba sin pausa; un Task con error cortaba el cierre | El aceptador sigue, pausa ante fallas repetidas y el cierre tolera Tasks fallidos | `767eb7a`, `ac84201` |
| Servidor | La primera parte de cada sesión corría en el hilo del aceptador: un cliente que no paraba de enviar demoraba la conexión de los demás | `await Task.Yield()` al empezar a atender | `1acf044` |
| Servidor | Una imagen subida quedaba huérfana ante un error inesperado al asignarla | Se compensa ante cualquier falla | `8d1182d` |
| Servidor | Si el historial no se podía registrar al cerrar sesión (base caída), el servidor conservaba la sesión y el cliente, ya en el menú anónimo, no podía volver a entrar | La sesión se cierra igual | `66c734f` |
| Servidor | Un cierre forzado podía dejar archivos `.tmp` para siempre | Se borran al arrancar | `e67fe64` |
| Dominio | Un precio mayor a lo que admite `DECIMAL(12,2)` fallaba en MySQL con un mensaje engañoso | Tope de 9.999.999.999 en dominio y cliente | `3cfeaaf`, `fa0a50f` |
| Dominio | Con el servidor en Windows, un usuario llamado `CON`, `NUL`, etc. no recibía comprobantes | Esos nombres se rechazan al registrarse | `877565e` |
| Dominio | Una falla pasajera al resolver una reserva la dejaba Pendiente hasta el próximo arranque | Hasta 5 intentos con 10 s de pausa (probado apagando MySQL durante el plazo) | `88d5a3e` |
| Cliente | Con todas las reservas Rechazadas o Canceladas, "Cancelar reserva" pedía un id para siempre | Avisa y vuelve al menú | `d25a614` |
| Cliente | Al modificar un modelo, dejar vacía la descripción la borraba sin aviso. Figuraba como error conocido en la documentación de la entrega 1 | Se conserva la actual y se muestran los valores vigentes | `e090be6` |
| Cliente | Con una ruta de imagen inválida (inexistente, `.gif`, demasiado grande), el modelo se creaba igual sin imagen | La ruta se valida antes del alta y se vuelve a pedir | `9c60a59` |
| Cliente | Sin entrada estándar (Docker sin `-it`) el cliente terminaba en silencio, y no ofrecía reintentar ante un host o una red inalcanzables | Aviso explícito y reintento | `afe2c78`, `7a2dfed` |

Se revisó y se dejó como está, a propósito, la regla de stock de la entrega 1: el stock nuevo tiene
que superar las reservas activas, incluidas las pendientes.

### 2.4 Coordinación de persistencia, archivos y tareas

El apagado, las transacciones y los archivos requieren políticas coherentes entre sí. Estos cambios
complementan la sección 2.2 y preservan las decisiones de la entrega 1 que siguen siendo aplicables.
Se verificaron con MySQL real, incluyendo fallos de DELETE y UPDATE provocados con triggers.

| Situación | Corrección | Commits |
|---|---|---|
| Si el apagado llegaba mientras una resolución esperaba el candado, la reserva igual se confirmaba después de pedido el cierre | La resolución espera el candado con el token de apagado. **Política:** una resolución que todavía no tomó el candado se abandona y la reserva queda Pendiente (se reprograma al arrancar). Una que ya lo tomó se completa, y el cierre la espera junto con su comprobante | `618074a`, `ec9c486` |
| El archivo de una subida se abría sin modo asíncrono | `FileStream` con `useAsync: true`, como el resto | `b848960` |
| Si el DELETE fallaba en MySQL, la baja ya había borrado la imagen y el modelo seguía vigente sin ella | **Baja recuperable**, mediante el puerto `IImagenesDeModelos`. La imagen se aparta (se renombra a `.baja`), se borra la fila y recién con la baja confirmada se descarta. Si la base falla, se restaura. Si no se puede apartar, la baja se rechaza como antes (SR3). Probado con un trigger que hace fallar el DELETE | `fbcc8e9`, `0fac864` |
| Si el commit de una subida tenía resultado incierto (la conexión se corta mientras MySQL confirma), borrar la imagen nueva podía dejar al modelo apuntando a un archivo inexistente | Solo se borra si la base confirma que no quedó asociada. Si no se puede confirmar, se conserva, y la **reconciliación del arranque** (base como fuente de verdad) borra las imágenes sin uso y resuelve las bajas interrumpidas: restaura el `.baja` si el modelo sigue existiendo y lo descarta si no | `6c4fed8`, `a539126`, `ea5e2e8` |
| Un usuario registrado antes de la regla de nombres (por ejemplo `x/y` o `con`) no recibía comprobante | Toda identidad tiene carpeta: el nombre tal cual si es válido, o con escapes `%XXXX` si no. Probado con usuarios heredados insertados en la base | `643e932` |

## 3. Modificaciones al código y su motivación

Cada modificación se presenta como problema → alternativas → decisión → beneficio frente al código
de la entrega 1. Los diagramas están en `docs/uml/`:

- componentes: `componentes.png`;
- clases del dominio: `clases-dominio.png`;
- aceptación y cierre: `secuencia-aceptacion.png`;
- reserva: `secuencia-reserva.png`.

### 3.1 De Threads a Tasks con async/await

**Antes.**

- El servidor creaba un `Thread` aceptador, que se bloqueaba en `Accept()`, y un `Thread` por cada
  cliente, que se bloqueaba en `Read()` sobre su socket.
- Cada reserva tenía su propio `Thread`, que dormía el plazo con `Thread.Sleep`.
- El cierre usaba un `volatile bool`, cerraba los sockets para despertar a los hilos bloqueados y los
  esperaba con `Join` y un timeout.
- Las conexiones activas estaban en una `List` protegida con `lock`.

**Problema.**

- Cada `Thread` reserva su propia pila y pasa casi todo el tiempo bloqueado esperando la red, así que
  el modelo no escala con la cantidad de clientes.
- `Thread.Sleep` no se puede cancelar.
- La letra prohíbe la clase `Thread`.

**Alternativas.**

1. Envolver el código sincrónico en `Task.Run`. Desaparece la palabra `Thread`, pero cada espera
   sigue bloqueando un hilo, ahora del pool, lo que es peor porque lo comparte todo el proceso.
2. Usar `async`/`await` con las APIs asíncronas reales de .NET.

**Decisión: la alternativa 2.**

- **Red:** `AcceptAsync`, `ReadAsync` / `ReadExactlyAsync`, `WriteAsync` y `ConnectAsync`.
- **Disco:** `FileStream` con `useAsync: true`.
- **Base:** MySqlConnector, con API asíncrona real.

Dos reglas para toda la migración:

- nunca bloquear sobre una Task (no hay `.Result`, `.Wait()` ni `GetAwaiter().GetResult()`);
- no usar `Task.Run` para disfrazar código sincrónico. El único `Task.Run` es el que aísla
  `Console.ReadLine` en la consola del servidor, porque no tiene versión asíncrona.

| Pieza | Entrega 1 | Entrega 2 |
|---|---|---|
| Aceptador | `Thread` + `Accept()` | Task `AceptarConexionesAsync` + `await AcceptAsync(token)`. El método async devuelve su Task al primer `await`, sin `Task.Run` |
| Atención de cada cliente | `Thread` por cliente | Task `AtenderAsync` por cliente |
| Conexiones activas | `List` + `lock` | `ConcurrentDictionary<int, ConexionDeCliente>` |
| Señal de ejecución | `volatile bool` | `CancellationTokenSource` |
| Espera del cierre | `Join(timeout)` por hilo | `await Task.WhenAll(...).WaitAsync(5 s)` |
| Espera de una reserva | `Thread.Sleep(plazo)` | `await Task.Delay(plazo, token)`, cancelable (sección 3.5) |
| Códec y transferencia de archivos | `Read`/`Write` bloqueantes | `LeerAsync`/`EscribirAsync`, `EnviarAsync`/`RecibirAsync` con `CancellationToken` |

**Beneficio.**

- Mientras una conexión espera bytes no ocupa ningún hilo: el `await` devuelve el hilo al pool, y un
  cliente lento no frena a los demás ni consume memoria de pila.
- La cancelación es cooperativa, con `CancellationToken`, en vez de cerrar sockets para provocar
  excepciones.
- El cierre es más simple y tiene un tope de tiempo explícito.
- Se mantuvieron la distinción entre `ConexionCerradaException` (el otro lado cerró entre dos tramas)
  y `TramaTruncadaException` (cerró a mitad de una), y la lectura exacta de cada campo.

**Cierre en Docker.** `docker stop` envía SIGTERM, y el servidor lo atiende con
`PosixSignalRegistration` (también Ctrl+C / SIGINT). La orden `salir` se lee solo si la consola es
interactiva (`!Console.IsInputRedirected`). Sin esa condición, en un contenedor sin `-i`,
`ReadLine()` devuelve `null` enseguida y el servidor se cerraría al arrancar.

### 3.2 De `lock` a un candado asíncrono (`CandadoGlobal`)

**Antes.** Un `lock` global (`EstadoEnMemoria.Candado`). Cada operación lo tomaba una vez y adentro
hacía leer → validar → modificar de forma atómica: por ejemplo, contar las reservas confirmadas y
confirmar una más sin pasarse del stock.

**Problema.** Ahora los datos están en MySQL y su acceso es asíncrono. Un bloque `lock` no puede
contener un `await`: el compilador lo prohíbe, porque el código después del `await` puede seguir en
otro hilo, y un monitor tiene que liberarlo el mismo hilo que lo tomó.

**Alternativas.**

1. `SemaphoreSlim(1, 1)` en memoria, con `await WaitAsync()` y `Release()` en un `finally`. Mantiene
   la semántica que se defendió en la entrega 1.
2. Sin candado en memoria: transacciones con `SELECT … FOR UPDATE` o un nivel de aislamiento
   serializable, y que MySQL coordine la concurrencia.
3. Un candado por modelo.

**Decisión: la alternativa 1** (`Servidor/Dominio/Servicios/CandadoGlobal.cs`).

- Es el cambio mínimo que preserva la corrección de la entrega 1: cada servicio sigue tomando el
  candado una sola vez, y las reglas de stock y estado se validan con los datos que se van a
  modificar.
- La alternativa 2 permitiría varias instancias del servidor, pero agrega complejidad (bloqueos de
  filas, deadlocks de la base, reintentos) sin beneficio para el alcance del obligatorio.
- La alternativa 3 complica el razonamiento cuando una operación toca varios modelos.

**Supuesto:** hay una sola instancia del servidor (sección 5).

**Costo:** las operaciones que toman el candado se ejecutan de a una. Es aceptable para la carga del
obligatorio, y como el candado se espera con `await`, mientras tanto no se bloquea ningún hilo.

### 3.3 De App.config a variables de entorno

**Antes.** Cada aplicación leía su `App.config` con `ConfigurationManager`, y el cliente solo
aceptaba una IP (`IPAddress.TryParse`).

**Problema.**

- En un contenedor, el App.config queda adentro de la imagen: cambiar un valor obliga a reconstruirla
  o a montar un archivo.
- Docker entrega la configuración con `-e` / `environment:`.
- El cliente tiene que llegar al servidor por el *nombre* de su contenedor, no por una IP fija.

**Alternativas.**

1. `appsettings.json` con Microsoft.Extensions.Configuration. Igual habría que montar el archivo o
   sobrescribirlo con variables, y suma una dependencia.
2. Un archivo montado como volumen.
3. Variables de entorno.

**Decisión: la alternativa 3** (`Common/ConfiguracionDeLaAplicacion.cs`).

- Todo valor tiene un default razonable, así las aplicaciones corren sin Docker sin configurar nada.
- Un valor mal formado lanza `ConfiguracionInvalidaException` y el proceso termina con un mensaje
  claro.
- `LeerHost` devuelve el texto tal cual, IP o nombre: el cliente lo resuelve al conectar.
- Se eliminaron los dos App.config y el paquete System.Configuration.ConfigurationManager.
- Las variables están en el `README.md`.

**El plazo de resolución de reservas** (`PLAZO_RESERVA_SEGUNDOS`, 30 s por defecto) se volvió
configurable a propósito: es un parámetro de operación, no una regla del protocolo. Permite probar y
demostrar el requerimiento 5 con plazos cortos sin recompilar. Los límites del protocolo, en cambio,
siguen siendo constantes de `Common`, por la devolución de la entrega 1.

**Beneficio.** La misma imagen sirve en cualquier entorno, la configuración queda visible en el
comando o en el compose, y el cliente puede usar el DNS interno de Docker.

### 3.4 De memoria a MySQL

**Antes.** El estado vivía en memoria (`EstadoEnMemoria`, con colecciones protegidas por el `lock`
global). Al reiniciar el servidor se perdía todo, y por eso también se borraban las imágenes al
arrancar y al apagar.

**Alternativas de acceso a datos.**

1. Entity Framework Core: un ORM con migraciones, que esconde el SQL.
2. ADO.NET con el driver oficial MySql.Data, cuyos métodos async fueron por mucho tiempo sincrónicos
   por dentro.
3. ADO.NET con MySqlConnector: async real y SQL explícito.

**Decisión: la alternativa 3**, con estas reglas:

- **Puertos en el dominio** (DIP / Variaciones Protegidas). `IRepositorioDeUsuarios`, `…DeModelos`,
  `…DeReservas` e `…DeActividades` están en `Servidor/Dominio/Repositorios/`. Las implementaciones
  `MysqlRepositorioDe*` están en `Servidor/Persistencia/`. `Program` hace el wiring, y el dominio no
  referencia MySQL.
- **SQL siempre con parámetros** (`@nombre`), nunca concatenando datos, contra la inyección SQL.
- **Transacciones** (`MySqlTransaction`) cuando una operación toca dos tablas: un alta de modelo o una
  reserva se guarda junto con su actividad del historial, o no se guarda ninguna de las dos.
- **Una conexión por operación**, abierta por `FabricaDeConexionesMysql`. El driver mantiene un pool,
  y así nunca se comparte una conexión entre clientes concurrentes.
- **Rehidratación** con fábricas `internal` (`Usuario.Restaurar`, `Reserva.Restaurar`, …). Las
  validaciones de alta siguen en los constructores públicos.
- **Conteos** con `SELECT COUNT(*)`. Por ejemplo, las reservas confirmadas de un modelo se cuentan
  para validar el stock.
- **Baja de un modelo:** `reservas.modelo_id` queda en `NULL` (`ON DELETE SET NULL`) y la reserva
  conserva `nombre_modelo`, así CR9 sigue mostrando el modelo después de la baja.

**Esquema** (`db/init.sql`):

- La base y las tablas usan `utf8mb4`, para guardar bien tildes y eñes.
- Los nombres de usuario y de modelo usan la colación `utf8mb4_0900_as_ci`: no distinguen mayúsculas
  (como la comparación `OrdinalIgnoreCase` del dominio) pero sí tildes, así "Peña" y "Pena" son
  distintos.
- El script se monta en `/docker-entrypoint-initdb.d/` y MySQL lo ejecuta una sola vez, con el
  volumen vacío. Los volúmenes existentes se actualizan explícitamente (sección 3.5.1).
- `reservas.precio_aprobado` y `reservas.fecha_aprobacion` conservan la aprobación. Son anulables
  porque las reservas pendientes, rechazadas o antiguas no necesariamente tienen esos datos.

**Fechas en UTC.** El dominio usa `DateTime.UtcNow` y la base guarda `DATETIME` en UTC. El protocolo
transmite las fechas y horas en UTC, y solo el cliente (y el comprobante) las convierte a hora local
para mostrarlas. Así, el plazo de una reserva se calcula igual aunque el contenedor del servidor
corra en otra zona horaria, y un cliente en otra zona ve su propia hora.

**Arranque.**

- El servidor reintenta la conexión con MySQL hasta 15 veces, con `Task.Delay` de 2 s, porque el
  contenedor de la base tarda en estar listo.
- Las imágenes ya no se borran todas al arrancar ni al apagar: pertenecen a modelos que ahora
  persisten. La baja normal elimina también la imagen (SR3); los resultados parciales ante fallos
  de disco y su recuperación se explican en la sección 3.4.1.
- Antes de aceptar clientes se **reconcilia** la carpeta de imágenes con la base, que es la fuente de
  verdad: se borran los archivos que ningún modelo usa (temporales de una subida cortada, o una
  imagen de un commit de resultado incierto) y se resuelven las bajas interrumpidas (sección 2.4).
- Después se recuperan comprobantes con datos históricos suficientes, con un presupuesto de 5 s,
  y se reprograman las reservas pendientes antes de aceptar clientes (sección 3.5).

**Fallas de la base durante la operación.** Responden `ER` sin cortar la sesión (sección 2.2).

**Beneficio.** Los datos sobreviven a reinicios y a la recreación de contenedores. El dominio sigue
sin depender de la tecnología de persistencia, y cada operación compuesta es atómica también en la
base.

### 3.4.1 Consistencia entre MySQL y archivos durante la baja de modelos

**Requisitos y decisiones.** CR4 exige que el modelo pertenezca al usuario y no tenga reservas
activas; SR3 incluye la eliminación de su imagen. La imagen es opcional en CR2: solo el nombre
vacío representa un modelo sin imagen. Una referencia no vacía cuyo archivo falta o es inaccesible
impide la baja, en vez de confundirse con ausencia legítima de imagen.

La decisión D6 de la entrega 1 (`E-276036-0.pdf`, pp. 30–31) establece que una baja incompleta no se
anuncia como completa; la limpieza de una imagen reemplazada puede ser de mejor esfuerzo. La
devolución escrita pide transferir imágenes por bloques. La aclaración oral sobre borrar todas las
imágenes al cerrar correspondía a OB1, con datos en memoria. En OB2 los modelos persisten y sus
imágenes se conservan al cerrar; no se atribuye esta adaptación a una nueva autorización docente.
La letra no prescribe una transacción común MySQL/disco ni esta estrategia de recuperación.

**Recorrido de la baja.** `ServicioDeModelos.EliminarModeloAsync` toma el `CandadoGlobal`, valida
propietario y reservas activas y coordina el puerto `IImagenesDeModelos` con el repositorio:

1. `ImagenesEnDisco.Apartar` renombra la imagen a `.baja`, sin sobrescribir. Una colisión, ausencia,
   bloqueo o falta de permisos detiene la operación antes de intentar el DELETE. Ninguna copia
   recuperable anterior se pierde.
2. El repositorio elimina el modelo y registra la actividad de baja en una transacción MySQL.
3. Si SQL falla, `Restaurar` intenta devolver la imagen a su nombre original. Se relanza la misma
   excepción SQL; un fallo de restauración no la reemplaza. La copia `.baja` se conserva y el log
   indica que queda recuperación pendiente.
4. Si SQL confirma, `Descartar` elimina el archivo apartado. Si falla, el modelo continúa eliminado
   y el servicio devuelve `false`. CMD 12 usa el ER existente: «El modelo fue eliminado, pero la
   limpieza de su imagen queda pendiente. Se reintentará al iniciar el servidor.» La sesión sigue
   sincronizada. El caso completo responde OK; no se agregan estados ni campos al protocolo.

**Reconciliación al iniciar.** MySQL es la fuente de verdad. Una referencia explícita se protege
antes de interpretar sufijos. Un `.baja` referenciado se restaura; uno sin referencia se descarta.
Si existen original y `.baja`, se conservan ambos y se informa el conflicto para revisión. Los
temporales y huérfanos sin referencias se limpian; las referencias ausentes o inaccesibles se
diagnostican sin borrar la fila ni inventar bytes. Descartar un archivo ya ausente y restaurar
una imagen ya restaurada son idempotentes.

La comparación de nombres se adapta a la carpeta real, incluso en Linux sobre un bind mount de
Windows. Un temporal vacío de nombre único permite comprobar su sensibilidad a mayúsculas y se
elimina en `finally`; una interrupción deja un `.tmp` limpiable. Si la comprobación falla, se
registra y se compara sin distinguir mayúsculas: puede conservar un residuo, pero protege posibles
imágenes válidas.

**Concurrencia.** Validar, apartar, eliminar en SQL y descartar o restaurar permanecen bajo el mismo
candado. Consultas, modificaciones, asociación de imágenes y nuevas reservas no observan el
intervalo con la imagen apartada. Una reserva pendiente previa o una resolución que obtiene primero
el candado impiden la baja. Una descarga ya abierta termina gracias a `FileShare.Delete`; si la baja
gana antes de abrir, se informa que la imagen no está disponible. Se conservan stock, CTS y
transiciones. El coste es serializar también operaciones cortas de metadatos de archivos, cuyas
APIs son sincrónicas. Se mantiene una única instancia del servidor.

Se utiliza renombrado recuperable porque borrar antes de SQL perdería la imagen ante rollback,
y recrear memoria después de un commit no revertiría MySQL. Agregar un marcado persistente, colas
o coordinadores de transacciones introduciría estados y ventanas adicionales fuera del alcance.
La implementación utiliza archivos, excepciones, Tasks y `SemaphoreSlim` del curso.

**Límites.** No hay atomicidad distribuida ni garantía de borrado físico ante permisos permanentes,
disco averiado o corte de energía. Tras un DELETE confirmado, el residuo permanece apartado hasta
restablecer el almacenamiento y reiniciar. Una restauración bloqueada deja la imagen temporalmente
no descargable y conserva su copia. Si faltan ambas copias, se necesita un backup y revisión humana.
Un commit con resultado incierto conserva o restaura la imagen; al iniciar, MySQL determina si está
referenciada. No hay reintentos continuos en segundo plano. Si no se puede enumerar el directorio,
el manejador existente detiene el arranque; los errores por archivo se registran sin perder otras
imágenes. El directorio debe ser exclusivo de EDISON: no se cubren escritores externos, varias
instancias ni cambios de capitalización durante la reconciliación.

SR3 se verifica para bajas completas y se comunican explícitamente los fallos recuperables. La
aceptación académica de un residuo físico durante un fallo permanente requiere consulta a la
cátedra; la recuperación elegida es una garantía adicional del equipo.

**Validación de bajas y recuperación de imágenes.** `Servidor.Tests` es un ejecutable .NET 8,
sin framework adicional, que devuelve un código distinto de cero si falla una aserción. Dobles de
repositorio y decoradores exclusivos de pruebas permiten provocar ventanas concretas sin cambiar
el código de producción. Los casos verificados son:

| Escenario y preparación ejecutada | Esperado y observado | Resultado y evidencia |
|---|---|---|
| Baja con imagen por servicio y MySQL reales | Fila, imagen y `.baja` ausentes; una actividad | PASS; suite y modo `--mysql` |
| Baja sin imagen | DELETE correcto sin archivos inventados | PASS; suite y `--mysql` |
| Reserva Pendiente/Confirmada o solicitante ajeno | Rechazo antes de tocar archivo o SQL | PASS; suite; reservas activas también en MySQL |
| Referencia ausente, colisión de `.baja`, bloqueo y montaje de solo lectura | No se ejecuta DELETE ni se sobrescribe la copia | PASS; suite y Linux `--permisos` |
| Trigger BEFORE DELETE con error 1644 | Rollback, misma excepción, bytes restaurados y ninguna baja registrada | PASS; `--mysql` |
| Bloqueo de `.baja` después del commit; CMD 12 por sesión TCP | Limpieza pendiente explícita, siguiente comando válido; al liberar y reconciliar se elimina | PASS; suite, `--mysql` y `--permisos` |
| Error SQL y restauración bloqueada | Se conservan fila, `.baja` y excepción 1644; al liberar se restauran los bytes | PASS; suite y `--mysql` |
| Terminación de proceso antes del DELETE/commit | Fila vigente e imagen restaurada sin actividad de baja | PASS; `--mysql` |
| Terminación después del commit y antes de descartar | Fila ausente, `.baja` eliminado y una sola baja registrada | PASS; `--mysql` |
| Reconciliación repetida con conflictos, ausencias, temporales, huérfanos y permisos | Recuperación o limpieza sin perder imágenes válidas; diagnósticos explícitos | PASS; suite, Linux nativo, bind mount y `--permisos` |
| Barreras durante baja y consulta, modificación, asociación, reserva o descarga concurrentes | Exclusión sin huérfanos; reserva activa impide baja; descarga íntegra o error controlado | PASS; suite determinista y sesiones TCP para respuesta parcial |
| Servidor Docker con login y descarga de 65537 bytes; reinicio y recreación de servidor/MySQL | Usuario, referencia e imagen idénticos desde host y TCP usando el mismo volumen y montajes | PASS; script Docker |

El 22/10/2026 el subconjunto de imágenes obtuvo **26 PASS / 0 FAIL** en Windows y **22 PASS / 0 FAIL /
4 NO APLICA** en Linux nativo y sobre bind mount. Los cuatro casos omitidos dependen de bloqueos
exclusivos de Windows; en Linux se probaron además apartar, descartar, restaurar y reconciliar en un
montaje real de solo lectura. Release compiló sin errores ni advertencias. Entorno: Windows build
26300, SDK 10.0.401, runtime 8.0.31; Docker Engine 28.5.2, MySQL 8.4.11 y Debian 12/runtime 8.0.32.

Las interrupciones terminan procesos que ejecutan el servicio y repositorio reales, con barreras
solo en pruebas. No equivalen a corte de energía ni corrupción del disco. Llenado físico del disco,
pérdida de respuesta de commit en la red y denegación total de enumeración quedan **NO COMPROBADOS**.
Los registros stdout/stderr y la transcripción se conservan en el directorio generado bajo `datos/`.
El script filtra los logs de cada arranque por `State.StartedAt` para no confundir mensajes antiguos
con disponibilidad actual. Las pruebas se reproducen con los comandos de la sección 3.5.1.

### 3.5 Reservas cancelables y comprobantes (requerimiento 5)

**Antes.** Cada reserva lanzaba un `Thread` que dormía el plazo y después la resolvía. Cancelar una
reserva pendiente solo cambiaba su estado: el hilo seguía vivo hasta despertar y recién ahí veía que
ya no tenía nada que hacer.

**Decisión.** `Servidor/Dominio/Servicios/ResolutorDeReservas.cs` es una fabricación pura que lleva
la cuenta de las esperas:

- Cada reserva pendiente tiene su propio `CancellationTokenSource`, en un
  `ConcurrentDictionary<Guid, CancellationTokenSource>`, vinculado
  (`CreateLinkedTokenSource`) al token de apagado del servidor.
- `Programar(id, demora)` lanza `await Task.Delay(demora, token)` y después resuelve la reserva:
  Confirmada si hay stock, Rechazada si no. La espera no ocupa ningún hilo.
- `Cancelar(id)` hace `Cancel()` sobre el CTS de esa reserva: el `Task.Delay` termina enseguida con
  `OperationCanceledException`. Así se cancela *el mecanismo*, no solo el estado.
- Por cualquier camino, al terminar, el CTS sale del diccionario y se dispone (`finally`): las
  reservas resueltas no quedan en memoria.
- La `OperationCanceledException` tiene dos causas y se tratan distinto:
  - **Cancelación del usuario:** es el final esperado. `ServicioDeReservas` ya guardó el estado
    Cancelada, y la espera se cancela recién después de guardarlo.
  - **Apagado del servidor:** la reserva no se toca y queda Pendiente en la base. Al arrancar,
    `ReprogramarPendientesAsync` la vuelve a programar con la demora restante,
    `max(0, creación + plazo − ahora)`, en UTC. Con persistencia, un reinicio no puede dejar
    reservas pendientes para siempre. Esto se probó matando el servidor con una reserva pendiente:
    al volver, se confirmó a los 20 s exactos de creada.
- **Carrera entre cancelar y resolver:** las dos operaciones toman el `CandadoGlobal`. La resolución
  relee la reserva dentro del candado y, si ya no está Pendiente, no hace nada.
- **Cierre:** el resolutor sigue sus Tasks y el cierre espera, con un tope de 3 s, a las reservas que
  se estaban confirmando. El límite es el candado: una resolución que todavía lo espera cuando llega
  el apagado se abandona, porque lo espera con el token de apagado, y la reserva queda Pendiente. Una
  que ya lo tomó se completa con su comprobante.
- **Fallas pasajeras:** si la resolución falla (por ejemplo, con MySQL caído), se reprograma hasta 5
  veces con 10 s de pausa. Cada reintento tiene su propio CTS, así que el usuario puede cancelarlo
  igual que la espera original.

**Beneficio frente a la entrega 1.** La cancelación termina inmediatamente la espera y el apagado
conserva las reservas pendientes. La generación del comprobante se realiza después del commit,
fuera del candado del dominio, para no retener a otros clientes mientras se escribe el disco.

### 3.5.1 Generación y recuperación de comprobantes de reservas aprobadas

**Información histórica.** Al aprobar, `Reserva.Confirmar(precio)` conserva `PrecioAprobado` y
`FechaAprobacion` (UTC). `MysqlRepositorioDeReservas` guarda `precio_aprobado` (`DECIMAL(12,2)`) y
`fecha_aprobacion` (`DATETIME`) junto con el estado Confirmada y la actividad Compra, en la misma
transacción. El usuario, el nombre histórico del modelo y la fecha de solicitud ya pertenecían a
la reserva. `DatosDeComprobante` reúne esos datos en una lectura inmutable, independiente del
estado actual del modelo y de la reserva. No se necesita una tabla adicional ni un ORM.

Después del commit se relee la reserva para generar el primer TXT con la misma precisión en
segundos de `DATETIME` que utiliza la recuperación. La rehidratación conserva UTC y no altera las
fechas de las transiciones. Así, ambos documentos coinciden en el mismo entorno y zona horaria.
Los TXT anteriores que difieran de los datos persistidos se conservan para revisión, sin sobrescribirlos.

Una cancelación posterior actualiza estado y `UltimaActualizacion`, pero conserva el precio y la
fecha de aprobación. El UPDATE mantiene los primeros valores no nulos. Modificar el precio del
modelo no altera el precio aprobado; eliminar el modelo deja su FK en NULL y conserva su nombre.
El comprobante acredita la aprobación que ocurrió: no pretende mostrar el estado vigente, que
se consulta mediante CR9. Cancelar mientras estaba Pendiente y rechazar por falta de stock no
completan estos datos ni generan Compra o comprobante.

**Archivo y publicación.** `ComprobantesEnDisco`, detrás de `IGeneradorDeComprobantes`, arma a mano
un TXT UTF-8 con id, usuario, modelo, precio y fechas de solicitud y aprobación. Las fechas se
muestran en hora local, con desfase y zona; su persistencia sigue siendo UTC. La ruta permanece
`DIRECTORIO_COMPROBANTES/<usuario>/<idReserva>.txt` y es accesible desde el host (sección 4).

Los nombres admitidos se usan tal cual como carpeta. Para usuarios históricos con separadores,
caracteres inválidos, extremos con punto/espacio o nombres reservados de Windows se mantienen
escapes `%XXXX`, con el mismo criterio en todos los sistemas. El `%` también se escapa para evitar
colisiones entre nombres literales y escapados. `Path.GetFullPath` verifica que la ruta permanezca
dentro del directorio configurado. Se presupone un directorio exclusivo, sin enlaces o escrituras
externas; se mantiene una sola instancia del servidor.

El directorio se crea al generar, de modo que su indisponibilidad no impida construir el servidor.
Cada intento escribe un temporal único junto al destino, con `FileStream` asíncrono, lo cierra y lo
publica con `File.Move` sin sobrescribir. Se limpian los temporales incompletos de esa reserva,
tanto del formato anterior como del actual, y el temporal propio en `finally`. Un `SemaphoreSlim`
del generador coordina publicación y limpieza entre intentos concurrentes sin tomar el candado
global. Un TXT existente que coincide se conserva sin reescribir; si difiere, se informa y también
se conserva para revisión (puede usar otro formato, saltos de línea o zona horaria).

**Fallo y recuperación.** Una falla de directorio, permisos, escritura o publicación se registra
con el id de reserva. La confirmación y la Compra ya persistidas continúan vigentes. Al iniciar,
después de reconciliar imágenes y antes de reprogramar pendientes y aceptar clientes,
`ServicioDeReservas.RecuperarComprobantesAsync` consulta Confirmadas y Canceladas y usa solamente
aprobaciones con ambos datos históricos. Recupera archivos faltantes sin volver a confirmar,
registrar compras, cambiar stock ni modificar SQL. La aprobación seguida de cancelación conserva
y puede recuperar el mismo documento, incluso si el modelo fue eliminado.

La operación tiene un presupuesto cancelable de **5 s**, compartido por consulta, verificación y
escritura. Atiende también al token de apagado. El límite es cooperativo: no garantiza interrumpir
una llamada sincrónica del sistema de archivos bloqueada en el sistema operativo. No se crean
tareas de reintento perpetuas. Si se agota el presupuesto o persiste un fallo, queda diagnosticado
y se reintenta en el siguiente arranque después de restablecer el almacenamiento. Un historial
muy grande puede agotar el presupuesto verificando los mismos archivos en sucesivos arranques y
dejar elementos finales sin recorrer; para ese volumen se necesitaría ampliar la estrategia.

**Reservas anteriores.** Los dos campos admiten NULL. No se infieren precio histórico ni fecha de
aprobación a partir del precio actual, de `UltimaActualizacion` o de actividades sin vínculo unívoco
con la reserva. Sin los datos suficientes no se fabrica un comprobante: se informa la cantidad de
reservas omitidas y se preserva cualquier TXT histórico existente. Una Cancelada sin datos pudo
haber sido cancelada antes de aprobarse; no se afirma que le falte un comprobante legítimo.

**Migración de una base existente.** `db/init.sql` contiene las columnas para volúmenes vacíos.
`db/migrations/001_datos_de_aprobacion.sql` comprueba cada columna en `information_schema` y agrega
solo la ausente. Es no destructivo e idempotente; si se interrumpe entre los ALTER, puede repetirse.
No rellena valores ni cambia filas antiguas. Docker no vuelve a ejecutar `init.sql` sobre un
volumen inicializado. Antes de iniciar esta versión sobre una base existente, detener el servidor,
respaldar la base y aplicar explícitamente la migración, conservando volumen y archivos.

Con Compose, desde la raíz del repositorio:

```powershell
Get-Content db/migrations/001_datos_de_aprobacion.sql -Raw | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -u root edison'
```

Para el despliegue manual cuyo contenedor MySQL se llama `edison-mysql`:

```powershell
Get-Content db/migrations/001_datos_de_aprobacion.sql -Raw | docker exec -i edison-mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -u root edison'
```

Después de aplicar la migración, verificar las columnas antes de iniciar la aplicación actualizada.
Con Compose:

```powershell
docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -u root edison -e "SHOW COLUMNS FROM reservas;"'
```

Con el contenedor del despliegue manual:

```powershell
docker exec -i edison-mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -u root edison -e "SHOW COLUMNS FROM reservas;"'
```

Deben aparecer `precio_aprobado` de tipo `decimal(12,2)` y `fecha_aprobacion` de tipo `datetime`,
ambas con `Null = YES`. Comprobar el éxito de la migración y de esta consulta; si falla un comando
o falta una columna, mantener detenido el servidor actualizado hasta resolverlo. Con las columnas
verificadas, iniciar la aplicación siguiendo el recorrido elegido del README.

Los comandos usan la contraseña ya configurada dentro del contenedor, sin imprimirla. Un
healthcheck que solo consulta las tablas no certifica estas columnas. La aplicación no ejecuta
migraciones automáticamente ni borra volúmenes.

**Validación.** Se ejecutan los siguientes comandos sobre datos aislados:

```powershell
dotnet build -c Release
dotnet run --project Servidor.Tests -c Release
pwsh -File Servidor.Tests/Probar-Docker.ps1 -Comprobantes
```

El script crea MySQL 8.4, volumen, red y servidor con nombres únicos. Usa credenciales públicas de
prueba, no lee `.env` y comprueba etiquetas antes de retirar sus recursos. Mantiene logs, datos y
publicación bajo `datos/`; no modifica bases ni montajes preexistentes. Requiere Docker Linux,
PowerShell 7 y SDK .NET con target net8.0. El modo sin `-Comprobantes` conserva la prueba de imágenes.
El modo ampliado parte de un esquema anterior, inserta una reserva histórica y aplica la migración
dos veces antes de probar el código actual.

Resultados del 23/10/2026: **43 PASS / 0 FAIL** en Windows (26 casos de imágenes y 17 de
comprobantes/reservas), y **39 PASS / 0 FAIL / 4 NO APLICA** tanto en Linux nativo como sobre bind
mount. Los cuatro omitidos siguen siendo bloqueos propios de Windows. Los escenarios adicionales
con MySQL, interrupción de proceso, permisos y Docker también finalizaron correctamente. Release
y publicación de pruebas compilaron sin errores ni advertencias, en el entorno descrito en 3.4.1.

| Escenario ejecutado | Esperado y observado | Resultado y evidencia |
|---|---|---|
| Aprobación normal con MySQL | Estado, datos históricos y una Compra persistidos; TXT auténtico | PASS; suite y modo `--comprobantes-mysql` |
| Escritura fallida después del commit; restablecer almacenamiento | Aprobación conservada y recuperación sin otra Compra | PASS; suite y MySQL; permisos también con bind mount Linux de solo lectura |
| Terminar proceso después del commit y antes de generar | SQL confirmado, TXT ausente; otro servicio recupera sin confirmar otra vez | PASS; MySQL real, barrera exclusiva de pruebas |
| Aprobación y cancelación posterior | Fecha y precio originales conservados; TXT histórico recuperable | PASS; suite y MySQL |
| Cambiar precio del modelo a 900 después de aprobar a 100 | Recuperación con precio 100 | PASS; suite y MySQL |
| Cancelar y luego eliminar el modelo | FK NULL; nombre, precio y fecha permiten recuperar el TXT | PASS; suite y MySQL |
| Repetir recuperación y ejecutarla concurrentemente | Un TXT, misma marca de escritura y una Compra; sin modificación SQL | PASS; suite y seis recuperaciones concurrentes con MySQL |
| Filas anteriores sin precio/fecha de aprobación y TXT histórico existente | No se inventan datos ni se sobrescribe el documento | PASS; suite y migración aplicada dos veces sobre esquema anterior |
| Usuario histórico con separador y otros nombres problemáticos | Carpeta escapada segura y texto con identidad original | PASS; suite y usuario histórico real en MySQL |
| Temporal incompleto y destino ocupado por un directorio | No se publica el parcial; se limpia y el siguiente intento genera el TXT | PASS; suite; temporal también recuperado tras recreación Docker |
| Presupuesto de arranque y apagado | Cancelación observada sin revertir aprobación | PASS; suite con generador cancelable |
| Trigger que rechaza insertar Compra | Rollback conjunto de estado y datos de aprobación | PASS; MySQL real |
| Cancelación de Pendiente, última unidad y reinicio de pendiente | Sin Compra/TXT al cancelar; una aprobación y un rechazo; pendiente reprogramada | PASS; suite y MySQL |
| Listado e historial después de cancelar | Estado Cancelada visible y Compra original única | PASS; MySQL real |
| Arranque, reinicio y recreación de servidor/MySQL con el mismo volumen y bind mounts | Dos aprobaciones recuperadas, incluida una cancelada con modelo eliminado; hashes idénticos, sin temporales | PASS; modo Docker ampliado y descarga de imagen por TCP |

La ejecución ampliada completa terminó con código 0. Una ejecución anterior agotó la espera de
disponibilidad durante la recreación y no se cuenta como PASS de ese escenario; se añadieron logs
de estado y marcas temporales ante fallos, y la repetición completa verificó la recreación.
Se conservaron ambos registros, sin atribuir una causa no comprobada al primer intento.

No hay una transacción atómica entre MySQL y archivos. El renombrado evita publicar un temporal
parcial durante el funcionamiento normal, pero no certifica durabilidad física ante un corte de
energía. Un disco permanentemente inaccesible, datos históricos insuficientes o un TXT existente
distinto requieren intervención. No se simularon disco físicamente lleno, fallo del hardware ni
pérdida de respuesta del commit en la red. La letra exige el comprobante de cada aprobación; los
datos históricos y la recuperación al iniciar son garantías adicionales elegidas por el equipo.
Estas pruebas focalizadas no completan la regresión integral de fase 6.

## 4. Docker

### 4.1 Problema anterior y alternativas

La configuración por entorno y la persistencia MySQL ya estaban implementadas, pero cliente y
servidor todavía dependían del SDK y de las rutas del host. Faltaban Dockerfiles propios y una
forma de acceder desde Windows a imágenes y comprobantes generados en contenedores.

Se consideraron publicación fuera de Docker y copia del resultado a un runtime, compilación en
una etapa SDK, y multistage SDK/runtime. La primera exige un paso externo y coordinación adicional;
la tercera está prohibida por OB2. Se eligió **una sola etapa SDK .NET 8** para construir cada
aplicación dentro de Docker, siguiendo la estructura docente adaptada a nuestros proyectos.
El beneficio es un recorrido comprensible y repetible sin .NET instalado en el host; el coste es
conservar el SDK y fuentes de compilación en imágenes mayores que las de runtime.

### 4.2 Construcción y configuración

`Servidor/Dockerfile` y `Cliente/Dockerfile` tienen exactamente un `FROM`, basado en
`mcr.microsoft.com/dotnet/sdk:8.0`. El contexto es la raíz del repositorio: cada uno copia su
proyecto y `Common`, restaura primero los `.csproj` para aprovechar caché y publica Release en
`/app`. El directorio de ejecución es `/app`; `ENTRYPOINT` en forma exec ejecuta `Servidor.dll`
o `Cliente.dll`. `EXPOSE 8080` solo documenta el puerto del servidor.

`.dockerignore` limita el contexto a los tres proyectos y excluye sus `bin/`, `obj/`, archivos
privados y datos locales. No se envían Git, `.local-context/`, el grafo ni el material docente.
`.env.example` contiene valores públicos de demostración; `.env` y `datos/` se ignoran en Git.
No se incluyen contraseñas en las imágenes ni se modifica App.config o el protocolo.

Las claves existentes siguen siendo la única configuración de aplicación. En contenedores se
definen explícitamente escucha, puerto, conexión MySQL y rutas de datos; no hizo falta modificar
C#. Las rutas relativas del host no son rutas del contenedor. La guía completa, con comandos
PowerShell y alternativa Bash, está en `README.md`.

### 4.3 Red, DNS y disponibilidad

La alternativa manual crea una red bridge de usuario con alias `mysql` y `servidor`. Compose usa
su red por defecto, con esos nombres de servicio. El cliente conecta a `servidor:8080` por el
protocolo TCP propio; el servidor conecta a `mysql:3306` mediante MySqlConnector y el usuario
de aplicación de `edison`. `localhost` en un contenedor designa ese mismo contenedor.

Solo se publica el puerto del servidor al host (8080 por defecto, configurable en Compose con
`EDISON_PUERTO_HOST`). MySQL no publica 3306 y el cliente no publica ningún puerto. Un cliente en
host usa el puerto publicado; un cliente dentro de la red usa siempre el puerto interno.

MySQL 8.4 permanece en un contenedor independiente. `db/init.sql` se monta en solo
lectura en `/docker-entrypoint-initdb.d/init.sql`. Se ejecuta una vez cuando el volumen está vacío;
no actualiza esquemas de volúmenes anteriores; su migración se explica en 3.5.1. El healthcheck de Compose y la espera manual
abren una conexión **TCP autenticada como la aplicación** y consultan las cuatro tablas.
No se usa solo `mysqladmin ping`, que puede dar éxito incluso con autenticación rechazada.
`depends_on: service_healthy` demora el arranque del servidor; no garantiza disponibilidad futura.
Se conservan también sus 15 intentos de conexión, separados por 2 s.

### 4.4 Persistencia y acceso desde host

Un volumen nombrado conserva `/var/lib/mysql`; Docker administra los archivos internos de la BD.
Para los archivos que el usuario debe consultar directamente se eligieron bind mounts:

| Origen host por defecto | Destino | Variable de aplicación |
|---|---|---|
| `./datos/imagenes` | `/app/imagenes` | `DIRECTORIO_IMAGENES` |
| `./datos/comprobantes` | `/app/comprobantes` | `DIRECTORIO_COMPROBANTES` |
| `./datos/descargas` | `/app/descargas` | `DIRECTORIO_DESCARGAS` |

El Explorador permite abrir las imágenes y `datos/comprobantes/<usuario>/<idReserva>.txt`.
Las descargas también quedan disponibles; para subir una imagen desde el cliente contenedorizado,
se coloca una copia de demostración en `datos/descargas` y se ingresa `/app/descargas/archivo.png`.
La letra exige acceso a imágenes y comprobantes; montar descargas es una decisión adicional del
equipo. `EDISON_DATOS` permite aislar demostraciones de Compose en otra carpeta exclusiva.

Se omite `VOLUME` en los Dockerfiles porque no selecciona una carpeta del host y puede crear
volúmenes anónimos. Los montajes explícitos hacen inequívoco dónde se escribe. Stop/start y
eliminar/recrear contenedores conservan información al reutilizar volumen y montajes. No usar
`down -v` para comprobar persistencia. El volumen y los archivos se deben conservar coherentemente;
no son backups. La reconciliación borra imágenes sin referencia en la BD: las carpetas deben ser
exclusivas de EDISON y nunca contener archivos personales o ajenos.

### 4.5 Clientes, fechas y señales

Sin Compose se usa `docker run --rm -it`. En Compose, `stdin_open` y `tty` permiten el menú y la
entrada de teclado; `profiles: [cliente]` evita iniciarlo con `up -d`. Se abre una terminal por
cliente ejecutando `docker compose run --rm cliente`, sin `container_name` ni puertos que impidan
varias instancias. `run` crea una instancia nueva; no equivale a ejecutar una segunda aplicación
en el contenedor servidor. El cliente puede reintentar si el servidor aún no escucha.

Cliente y servidor reciben `TZ=America/Montevideo`. La imagen probada incluye los datos IANA de
esa zona. Se mantiene UTC en SQL y en el protocolo, con conversión local al mostrar fechas y
generar comprobantes. La verificación compara fechas de aplicación y SQL además de revisar `date`.

Se preservan SIGTERM/SIGINT y la lógica de cierre de las fases anteriores. Exec ENTRYPOINT deja a
.NET como proceso principal. Se usan **20 s de gracia** mediante `--stop-timeout 20` o
`stop_grace_period: 20s`, con margen sobre los topes habituales de 5 + 5 + 3 s. Los reintentos de
cierre incompleto y operaciones extraordinariamente lentas pueden exceder ese plazo. Los logs y
exit code permiten distinguir un cierre normal; SIGKILL no ofrece las mismas garantías.

### 4.6 Beneficio, límites y evidencia

Se entregan ambos Dockerfiles y una guía completa sin Compose, como exige la página 3 de la
letra. Compose es opcional para la cátedra y se agrega por decisión del equipo: concentra tres
servicios, configuración, disponibilidad, persistencia e interactividad. No se agrega RabbitMQ,
otra API ni otro motor. Se conserva una sola instancia del servidor porque el candado es local
al proceso. Las descargas compartidas pueden sobrescribirse si tienen el mismo nombre. En Linux,
los archivos pueden pertenecer a root por el usuario predeterminado del SDK. Las etiquetas de
imágenes elegidas reciben actualizaciones.

La integración Docker comprueba persistencia y recuperación con reinicio y recreación; no completa
la regresión exhaustiva de fase 6. Docker por sí solo no coordina MySQL y disco: las políticas de
imágenes y comprobantes se describen en 3.4.1 y 3.5.1. Se conservan las limitaciones ante fallos
permanentes, datos antiguos insuficientes y operaciones de commit con resultado incierto.


## 5. Supuestos

1. **Una sola instancia del servidor.** El `CandadoGlobal` vive en memoria y alcanza para serializar
   las operaciones sobre la base mientras haya un único proceso servidor (sección 3.2).
2. **Reservas pendientes durante un apagado.** No se cancelan ni se rechazan: quedan Pendiente y, al
   volver el servidor, se reprograman con el tiempo que les quedaba. Si el plazo venció mientras el
   servidor estaba apagado, se resuelven apenas arranca.
3. **El comprobante no revierte la confirmación.** Se genera después de confirmar la reserva en la
   base. Si escribirlo falla (por ejemplo, disco lleno), el error se registra en la consola del
   servidor y la reserva sigue Confirmada. El precio y la fecha de aprobación persistidos permiten
   recuperar el TXT faltante al iniciar; la recuperación no registra otra Compra (sección 3.5.1).
4. **Cancelar una reserva ya confirmada no borra su comprobante.** Como en la entrega 1, una reserva
   confirmada se puede cancelar. El comprobante documenta que la aprobación ocurrió, y el estado
   vigente se consulta en *Mis reservas* (CR9).
5. **Nombres de usuario.** Tienen entre 3 y 20 caracteres: letras (con tildes y ñ), números,
   espacios, `.`, `-` y `_`, y empiezan y terminan con letra o número. Tampoco pueden ser un nombre
   que Windows reserva para dispositivos (`CON`, `NUL`, `COM1`, …). No distinguen mayúsculas pero sí
   tildes. Estas restricciones son nuevas en esta entrega: el nombre también es la carpeta de los
   comprobantes del usuario, y así el servidor puede generarlos en cualquier sistema operativo.
6. **Plazo de resolución configurable** con `PLAZO_RESERVA_SEGUNDOS`: 30 s por defecto, entre 1 s y
   un día (sección 3.3).
7. **Cierre por consola.** La orden `salir` solo se acepta con una consola interactiva. En Docker, el
   servidor se cierra con `docker stop` (SIGTERM), como habilita la letra.
8. **Tope del cierre.** El cierre espera hasta 5 s al aceptador, 5 s a las conexiones de los clientes
   y 3 s a las reservas que se estaban confirmando. Normalmente todo termina en milisegundos, y los
   topes solo evitan que el cierre quede colgado. En el peor caso suman 13 s, más que los 10 s que
   `docker stop` espera por defecto antes de forzar la terminación. El despliegue de la sección 4
   configura 20 s de gracia; se puede indicar también con `docker stop -t 20`.
9. **Precio.** Como en la entrega 1, el precio de un modelo se redondea a un valor entero. El máximo
   es 9.999.999.999, el mayor entero que entra en la columna `DECIMAL(12,2)`.
10. **Modificar un modelo.** El cliente muestra los valores vigentes. Dejar la descripción vacía
    conserva la actual, y el resto de los campos se vuelve a ingresar.
11. **Falla al resolver una reserva.** Si la resolución falla, por ejemplo con MySQL caído justo al
    vencer el plazo, se reintenta hasta 5 veces, con 10 s entre cada intento.

## 6. Errores conocidos

1. **MySQL caído durante más de 40 s al vencer el plazo de una reserva.** Agotados los 5 intentos,
   la reserva queda Pendiente hasta el próximo arranque del servidor, que la reprograma.
2. **Recuperación limitada por datos y almacenamiento.** Una terminación tras el commit puede dejar
   el TXT pendiente: se recupera al iniciar si existen los datos históricos y el almacenamiento
   responde. Reservas antiguas sin precio o fecha de aprobación no pueden reconstruirse con
   autenticidad. Un TXT existente distinto se conserva para revisión, y fallos permanentes o el
   agotamiento del presupuesto de arranque requieren intervención o un próximo reinicio (3.5.1).
3. **Subida de imagen a un modelo ajeno o inexistente.** El modelo y el permiso se validan cuando
   termina la recepción del archivo, no con el anuncio. Un usuario puede transferir hasta 10 MiB que
   después se descartan con un `ER`: el archivo se borra y no queda huérfano.

## 7. Declaración de uso de IA

Según las pautas de la letra, para cada uso se indica (a) la herramienta y (b) el contexto. Todo el
contenido de los usos ya cerrados fue revisado y verificado por el equipo, que es responsable de él.
Las intervenciones cuya revisión humana sigue pendiente se indican expresamente.

### Andrés Bustamante

**Herramienta:** Claude Code (Anthropic), modelo Claude Opus 5.5, el 20 de octubre de 2026.

| Contexto de uso | Sobre qué parte | Verificación |
|---|---|---|
| Análisis | Revisión del repositorio contra la letra y el plan de trabajo, para detectar faltantes y errores en lo ya integrado | Se discutió cada observación antes de corregirla. Invertir el orden de la baja se descartó porque rompía la garantía de SR3. Se adoptó la baja recuperable explicada en la sección 2.4 |
| Coordinación de persistencia | Implementación de las correcciones de la sección 2.4 | Cada una se reprodujo y se volvió a probar con MySQL real: triggers que hacen fallar DELETE y UPDATE, usuarios heredados insertados en la base, carpeta de imágenes desordenada antes de arrancar |
| Asistencia de git | Resolución de los conflictos de un `git pull` entre los cambios locales y las fases 1 a 4 | Se verificó que el código resultante quedara idéntico al de `develop` |
| Revisión técnica | Revisión de todo el código por áreas (protocolo, servidor, dominio y persistencia, cliente), con subagentes de Claude Code en modo solo lectura | Cada observación se contrastó con el código antes de corregirla. Se descartaron los que no eran errores (por ejemplo, la regla de stock de la entrega 1) |
| Implementación asistida | Las correcciones de las secciones 2.2 y 2.3 | Cada cambio se compiló en Release sin advertencias y se probó contra el servidor real con MySQL en Docker: registro con ñ, reservas confirmadas, rechazadas y canceladas, comprobante, base caída con la sesión viva, reinicio con una reserva pendiente, nombres de usuario inválidos |
| Herramienta de prueba | Un cliente de prueba descartable que habla el protocolo usando `Common` (no forma parte de la entrega) | Se usó solo para ejecutar los escenarios anteriores |
| Borrador de documentación | `README.md`, `docs/protocolo.md`, los diagramas PlantUML de `docs/uml/` y este documento | Se revisaron contra el código; los diagramas se exportaron y se controlaron visualmente |

### Juan *(completar)*

*Herramientas y contexto de uso en las fases 1 a 4: configuración por entorno, migración async,
persistencia MySQL y cancelación de reservas con comprobantes.*

### Sebastián Luciardi *(completar)*

*Herramientas y contexto de uso en Docker (fase 5) y en la regresión (fase 6).*

### Asistencia en gestión de imágenes: revisión personal pendiente

**Herramienta:** Codex (OpenAI), 22 de octubre de 2026.

**Contexto:** lectura de las letras y de D6, contraste del código con Graphify y documentación,
reproducción de fallos, implementación focalizada de la baja de imágenes, creación de pruebas
aisladas, ejecución de compilación Release y escenarios MySQL/Docker, y borrador documental.
Los resultados automáticos y sus límites se detallan en 3.4.1. La revisión académica personal del
equipo y su capacidad de explicar y defender los cambios quedan pendientes; no se atribuye esta
intervención a un integrante ni se afirma una verificación humana que todavía no ocurrió.

### Asistencia en comprobantes y documentación: revisión personal pendiente

**Herramienta:** Codex (OpenAI), 23 de octubre de 2026.

**Contexto:** lectura de la letra y documentación del equipo, consultas de Graphify contrastadas
con el código, implementación de datos históricos de aprobación, migración SQL no destructiva,
publicación y recuperación de comprobantes, pruebas aisladas de archivos y MySQL/Docker y
reformulación de este documento. Se preservaron las correcciones docentes y las limitaciones.
Los resultados automáticos se detallan en 3.5.1. La revisión personal del equipo y la explicación
académica de los cambios siguen pendientes; no se afirma una validación humana aún no realizada.
