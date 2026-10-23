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
| 1. Migrar de Threads a Tasks con async/await | Completo: el código no usa la clase `Thread`, y todo el I/O usa las APIs `*Async` reales | Sección 3.1 |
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

### 2.2 Problemas detectados en la revisión de esta entrega

Al revisar el sistema migrado contra la letra y probarlo de punta a punta con MySQL en Docker,
aparecieron estos problemas. Cada uno se corrigió en su propia rama:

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

### 2.3 Auditoría completa del código

Antes de la entrega se auditó todo el código por áreas: protocolo, red y comandos del servidor,
dominio y persistencia, y consola del cliente. Cada hallazgo se verificó contra el código y se
corrigió solo si era un error real. Los arreglos se probaron contra el servidor real con MySQL y con
el cliente manejado por entrada estándar.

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

### 2.4 Informe de auditoría del equipo sobre las fases 1 a 4

Un integrante auditó las fases 1 a 4, con pruebas contra MySQL real y fallas provocadas con triggers,
y lo contrastó con la documentación de la entrega 1. Su informe tenía nueve hallazgos. Los de la
tabla 2.2 ya estaban corregidos (cierre sin esperar comprobantes, cancelación no guardada, solo la
primera dirección DNS, precio fuera de rango). Los restantes se corrigieron así:

| Hallazgo del informe | Corrección | Commits |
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
  volumen vacío.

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

**Fallas de la base durante la operación.** Responden `ER` sin cortar la sesión (sección 2.2).

**Beneficio.** Los datos sobreviven a reinicios y a la recreación de contenedores. El dominio sigue
sin depender de la tecnología de persistencia, y cada operación compuesta es atómica también en la
base.

### 3.4.1 Auditoría H-04: baja de imágenes y recuperación

**Alcance y fuentes.** Rama `fix/baja-imagenes-consistente`, iniciada desde `develop` en
`53e71d913431f918631ba601663bacf8e089557d`, actualizado con `git pull --ff-only origin develop`.
Esta auditoría corresponde a H-04 antes de la regresión integral de fase 6. H-02/H-03 se mantienen
en su estado anterior, para otra rama después de la integración por el usuario.

La letra OB2 se leyó completa: su página 2 hereda los requisitos funcionales de OB1, exige Tasks,
persistencia y acceso desde host; su página 3 exige streams y prohíbe los serializadores existentes.
CR4 (OB1, p. 2) impide la baja con reservas activas y exige propiedad. SR3 (OB1, p. 3) incluye la
eliminación de la imagen. La letra no prescribe una transacción común entre MySQL y disco ni una
arquitectura de recuperación. **D6** (`E-276036-0.pdf`, pp. 30–31) es una decisión histórica del
equipo: la baja no se anuncia completa si falla eliminar su imagen; la limpieza de una imagen
reemplazada puede ser de mejor esfuerzo. La devolución escrita pide enviar imágenes por bloques;
no es una observación literal sobre la baja física. La referencia a borrar todas las imágenes al
cerrar proviene de la aclaración oral comunicada por el equipo para OB1, con datos en memoria.
En OB2 sería incompatible con conservar los modelos persistidos: no se reintroduce `EliminarTodas()`.
Esta adaptación no se atribuye a una autorización oral nueva.

El Markdown maestro conserva análisis del commit `69d950c` y afirmaciones anteriores a la fase 5;
se usó para orientar la revisión, contrastándolo con el código y los Dockerfiles actuales. No se
modificó. Las tres presentaciones web no resultaron accesibles con el lector web; se consultaron
los ejemplos locales docentes de `FileStream`, bloques, Tasks y `async/await`. Se utilizan esos
mecanismos, excepciones y `SemaphoreSlim`, sin atribuir al docente este diseño de recuperación.

**Diagnóstico antes de corregir.**

| Requisito/decisión | Código y comportamiento anterior | Fallo, consecuencia y garantía elegida |
|---|---|---|
| CR4/SR3; imagen opcional en CR2 | `Apartar` retorna sin error cuando `File.Exists` da false | Una referencia ausente/inaccesible se confundía con no tener imagen y se permitía el DELETE. Solo el nombre vacío representa ausencia legítima; una referencia no vacía debe poder apartarse |
| SR3 y recuperación tras SQL fallido | `Apartar` mueve con `overwrite: true` | Una copia `.baja` previa podía perderse. Se rechaza la colisión sin tocar SQL ni ninguna copia |
| D6: no anunciar una baja incompleta como completa | `Descartar` registra el error; CMD 12 devuelve siempre OK | Bloqueando el `.baja`, el modelo desaparecía pero el cliente recibía éxito total. Se comunica el resultado parcial sin recrear un modelo ya eliminado |
| Persistencia OB2-3; conservar error SQL | `Restaurar` registra fallos; el servicio relanza SQL | El error SQL ya se preservaba. Se explicita si queda recuperación pendiente; se conserva `.baja`, se diagnostica y se reintenta al arrancar |
| Integridad de imágenes referenciadas | `Reconciliar` compara nombres con el set sensible a mayúsculas | En Windows borraba una imagen válida si la referencia usaba otra capitalización. También se comprobó un contenedor Linux sobre bind mount insensible. La comparación se ajusta a la carpeta real, no al SO del proceso |
| Diagnóstico de corrupción externa | La referencia sin original ni `.baja` no producía aviso | Se informa la falta o inaccesibilidad, sin borrar la fila, inventar bytes ni declarar restauración exitosa |

Las tres primeras deficiencias, la pérdida por capitalización y el diagnóstico ausente se
reprodujeron: **20 PASS y 5 FAIL** sobre 25 pruebas del comportamiento original. El mecanismo
anterior ya restauraba correctamente un rollback normal y conservaba la copia si fallaba
restaurar. No se presenta esa parte como una nueva corrección ni toda excepción absorbida como defecto.

**Implementación y garantía.**

- `ImagenesEnDisco.Apartar`: `File.Move` sin sobrescritura ni comprobación previa que oculte errores.
  Si falla por ausencia, permisos, bloqueo o colisión, no se intenta el DELETE.
- `Descartar` y `Restaurar`: devuelven si se completó la operación y registran los errores de disco.
  El nombre vacío sigue siendo válido para un modelo sin imagen. Descartar un archivo ya ausente
  y restaurar una imagen ya restaurada son idempotentes.
- `ServicioDeModelos.EliminarModeloAsync`: devuelve `false` únicamente cuando el DELETE terminó
  correctamente y la limpieza física quedó pendiente. Ante excepción SQL intenta restaurar y
  relanza **la misma excepción**; el error de restauración no la reemplaza.
- `EjecutorDeComandos.BajaDeModeloAsync`: mantiene OK en el caso completo. El parcial utiliza ER
  existente, con el texto: «El modelo fue eliminado, pero la limpieza de su imagen queda pendiente.
  Se reintentará al iniciar el servidor.» La sesión continúa sincronizada. No se agregan estados ni
  campos al protocolo y no se induce a reintentar suponiendo que el modelo sigue existiendo.
- `Reconciliar`: la referencia explícita se protege antes de interpretar sufijos. Un `.baja` de
  imagen referenciada se restaura; sin referencia se descarta. Si existen original y `.baja`, se
  conservan ambos y se diagnostica el conflicto para revisión, sin decidir arbitrariamente qué
  bytes son válidos. Se limpian temporales y huérfanos y se avisa sobre referencias inaccesibles.
- La sensibilidad a mayúsculas se comprueba con un temporal vacío de nombre único, comparando
  una variante del nombre en la misma carpeta y eliminándolo en `finally`. Una interrupción deja
  un `.tmp` recuperable por la limpieza existente. Si la comprobación falla, se registra y se usa
  comparación conservadora insensible: puede conservar un residuo, pero evita borrar una posible
  imagen válida. Esto cubre también los bind mounts de Windows usados desde Linux.

**Concurrencia y alternativas.** Se conserva el alcance de `CandadoGlobal` y una sola instancia:
validar → apartar → DELETE/actividad transaccionales → descartar o restaurar permanecen dentro de
la misma sección crítica. Así una modificación, asociación de imagen o nueva reserva no observa
el intervalo con la imagen apartada. No se copia el marcado temporal de OB1: con MySQL haría falta
coordinar ese estado y más ventanas de fallo. El coste es serializar también operaciones cortas
de metadatos de archivos; no se afirma que esas APIs sean asíncronas. Una descarga ya abierta
termina por `FileShare.Delete`; si la baja gana antes de abrir, se responde imagen no disponible.
Una reserva pendiente previa o la resolución que gana el candado impiden la baja por reservas
activas. No se alteran stock, CTS ni transiciones. Se descartan borrar antes de SQL (pérdida ante
rollback), reconstruir memoria tras commit (no revierte MySQL) y agregar colas o coordinadores de
transacciones. El fix modifica resultados y comprobaciones del mecanismo existente.

**Límites.** No existe atomicidad distribuida MySQL/disco ni garantía de borrado físico ante permisos
permanentes, disco averiado o corte de energía. Tras un DELETE confirmado no se resucita la fila:
el residuo permanece apartado hasta que vuelva a ser posible borrarlo y se reinicie el servidor.
Una restauración bloqueada deja la imagen temporalmente no descargable, pero conserva su copia
para el próximo arranque. Si ambas copias faltan, hacen falta una copia de seguridad y revisión
humana. Si el commit arroja una excepción de resultado incierto, conservar/restaurar la imagen es
la opción segura; al reiniciar MySQL decide si es referenciada o huérfana. No hay reintentos
continuos en segundo plano. Si ni siquiera se puede enumerar la carpeta, el arranque falla con el
manejador de errores existente; los fallos por archivo se registran sin borrar otras imágenes.
El directorio debe ser exclusivo de EDISON. No se cubren escritores externos, varias instancias
ni el cambio de política de capitalización mientras corre la reconciliación.

SR3 queda comprobado para bajas completas y con tratamiento explícito de los fallos recuperables.
La aceptación académica de un residuo físico durante un fallo permanente sigue siendo una duda
normativa para la cátedra; no se declara como nueva exigencia docente la recuperación elegida.

**Pruebas reproducibles.** `Servidor.Tests` es un ejecutable .NET 8 que devuelve código distinto de
cero si falla una aserción; no usa un framework nuevo. Su acceso a clases internas se declara en
`Servidor.csproj`. No se modifican las implementaciones para inyectar fallos: dobles de repositorio
y un decorador exclusivo de pruebas permiten alcanzar cada ventana. Los logs y datos se generan
bajo `datos/`, ya ignorado, y no se versionan.

```powershell
dotnet build -c Release
dotnet run --project Servidor.Tests -c Release
pwsh -File Servidor.Tests/Probar-Docker.ps1
```

El script crea nombres únicos, MySQL 8.4 en volumen nuevo, red y servidor exclusivos. Usa las
credenciales públicas de prueba que contiene, sin leer `.env`; comprueba etiquetas antes de
retirar sus recursos. Conserva `datos/edison-h04-<id>/salida.log`, transcripción PowerShell, publicación y datos como
evidencia local. No toca el MySQL ni volúmenes preexistentes. Requiere Docker Linux, .NET SDK con
target net8.0 y PowerShell 7. Se vuelve a ejecutar sobre una base nueva cada vez.

**Resultados de esta revisión (22/10/2026).** Windows 11 build 26300, SDK 10.0.401 compilando
net8.0 y runtime 8.0.31; Docker Engine 28.5.2, MySQL 8.4.11 y Debian 12 con runtime 8.0.32.
La suite final agrega la carrera con resolución: **26 PASS / 0 FAIL** en Windows; **22 PASS / 0
FAIL / 4 NO APLICA** tanto en Linux nativo como sobre el bind mount. Los cuatro NO APLICA son
bloqueos exclusivos de Windows: en Linux se ejecutan además fallos reales de montaje de solo
lectura para apartar, descartar, restaurar y reconciliar. La compilación Release tiene cero
advertencias y cero errores.

| ID | Preparación y pasos efectivamente ejecutados | Esperado → observado | Estado/evidencia |
|---|---|---|---|
| I01 | Modelo con imagen; baja por servicio y repositorio MySQL reales | Fila, imagen y `.baja` ausentes; una actividad → coinciden | PASS; suite y modo `--mysql` |
| I02 | Modelo con nombre de imagen vacío; baja | DELETE y sin archivos inventados → coincide | PASS; suite y `--mysql` |
| I03 | Pendiente/Confirmada y solicitante ajeno; intentar baja | Rechazo antes de tocar archivo/SQL → coinciden | PASS; suite; activas también en MySQL |
| I04 | Referencia sin archivo, `.baja` anterior, bloqueo Windows y mount read-only | No DELETE ni sobrescritura → coinciden | PASS; suite, Linux `--permisos` |
| I05 | Trigger BEFORE DELETE con SIGNAL 45000 (error 1644) | Rollback, misma excepción SQL, bytes restaurados, sin actividad de baja → coinciden | PASS; `--mysql` |
| I06 | Bloquear `.baja` después del commit real; CMD 12 también por sesión TCP de prueba | SQL confirmado, limpieza pendiente, ER explícito, siguiente CMD válido; liberar y reconciliar → coinciden | PASS; suite, `--mysql`, `--permisos` |
| I07 | Trigger de fallo SQL más bloqueo del archivo apartado | Misma excepción 1644, fila y `.baja` conservados; liberar y reconciliar restaura bytes → coinciden | PASS; suite y `--mysql` |
| I08 | Proceso hijo con servicio real detenido por decorador antes del DELETE; terminarlo y reconciliar | Fila vigente y restauración íntegra sin baja registrada → coinciden | PASS; `--mysql` (interrupción de proceso real, ventana instrumentada solo en pruebas) |
| I09 | Mismo mecanismo después del commit MySQL y antes de Descartar; terminar y reconciliar | Fila ausente, `.baja` eliminado, una baja registrada → coinciden | PASS; `--mysql` |
| I10 | Repetir reconciliación con `.baja` referenciado/no referenciado, conflicto, referencia ausente, temporal, huérfano y permisos | Recupera/limpia sin perder imágenes válidas; conflictos y ausencias se diagnostican → coinciden | PASS; suite, Linux nativo, bind mount y `--permisos` |
| I11 | Barreras TaskCompletionSource durante baja; consulta, modificación, asociación y reserva concurrentes; resolución primero; descarga abierta/tardía | Exclusión, sin asociaciones/reservas huérfanas, reserva activa impide baja; descarga íntegra o error controlado → coinciden | PASS; suite determinista (repositorios dobles), sesiones TCP para parcial |
| I12 | Servidor Docker real: login y descarga de 65537 bytes; reiniciar; recrear servidor y MySQL usando el mismo volumen y mounts de la prueba | Referencias, usuario e imagen idénticos desde host y TCP → coinciden tras arranque, restart y recreación | PASS; `datos/edison-h04-e044d7d9aa05/salida.log` |

La ejecución completa `edison-h04-e044d7d9aa05` finalizó con código 0. `salida.log` registra explícitamente stdout/stderr de las tres suites, MySQL, permisos y los tres accesos TCP de I12; `ejecucion.log` conserva la transcripción PowerShell. Los recursos Docker exclusivos del script se retiraron al terminar; los datos y logs locales se conservan. Los errores inducidos de SQL/disco y las conexiones rechazadas mientras MySQL arranca forman parte de la preparación, no son aserciones fallidas.

Las ventanas I08/I09 prueban terminación de un proceso que ejecuta el servicio y el repositorio
reales con MySQL Docker, no un SIGKILL aleatorio del binario Servidor. No simulan corte físico de
energía ni corrupción del disco. Llenado físico del disco, pérdida de confirmación en red durante
el commit y denegación total de enumeración quedan NO COMPROBADOS: no se infiere PASS del código. El primer ensayo I12 encontró una espera defectuosa del script
que leía mensajes de un arranque anterior; se corrigió para filtrar por `State.StartedAt` antes de
repetirlo. No se cuenta ese primer ensayo como PASS de recreación.

**Pendientes.** Revisión personal del equipo, commits/push e integración manual a `develop` mediante merge
`--no-ff` por el usuario, sin PR y conservando la rama. En fase 6 se repiten despliegue completo cliente/servidor,
cargas concurrentes reales, cambio de imagen por CMD 15 y regresión de stock/cancelación/cierre.
No se declara completada esa fase ni se autoriza iniciar H-02/H-03 con esta auditoría.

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

**Comprobante** (`Servidor/ComprobantesEnDisco.cs`, detrás del puerto `IGeneradorDeComprobantes`):

- Cada reserva confirmada genera `DIRECTORIO_COMPROBANTES/<usuario>/<idReserva>.txt`, con id,
  usuario, modelo, precio y fechas de solicitud y de confirmación, en hora local y con su zona.
- El texto se arma a mano: no pasa por ningún serializador.
- Se escribe en un `.tmp` y después se mueve, para no dejar un comprobante a medias.
- El nombre de usuario se usa como carpeta, con estas reglas:
  - el registro solo acepta nombres válidos como carpeta, así que lo normal es usar el nombre tal
    cual;
  - un nombre que no sirve (de un usuario anterior a esa regla) se escribe con escapes `%XXXX`. Esto
    aplica a los separadores, los caracteres que Windows no admite, el `.` o el espacio en los
    extremos y los nombres reservados, con el criterio de Windows en cualquier sistema operativo.
    Como el `%` también se escapa, dos usuarios distintos nunca comparten carpeta;
  - se verifica que la ruta final (`Path.GetFullPath`) quede dentro de `DIRECTORIO_COMPROBANTES`.
- Se genera después de confirmar en la base y fuera del candado, para no retener a los demás clientes
  mientras se escribe el disco. Si falla, se registra en la consola y la confirmación no se revierte
  (sección 5).

**Beneficio frente a la entrega 1.**

- Una cancelación libera de inmediato el recurso de la espera.
- El apagado no pierde reservas.
- Cada reserva aprobada deja un comprobante que se puede ver desde el host (sección 4).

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

MySQL 8.4 permanece en un contenedor independiente. `db/init.sql`, sin cambios, se monta en solo
lectura en `/docker-entrypoint-initdb.d/init.sql`. Se ejecuta una vez cuando el volumen está vacío;
no actualiza esquemas de volúmenes anteriores. El healthcheck de Compose y la espera manual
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

La integración Docker es una verificación acotada de esta fase, no la regresión exhaustiva
de la fase 6. Los riesgos H-02/H-03
(fallo o interrupción entre confirmación y comprobante, sin recuperación durable) y H-04
(fallos al limpiar/restaurar imágenes) siguen pendientes de evaluación normativa/regresión.
Docker no resuelve esas ventanas y no se cambió la semántica de reservas para ocultarlas.


## 5. Supuestos

1. **Una sola instancia del servidor.** El `CandadoGlobal` vive en memoria y alcanza para serializar
   las operaciones sobre la base mientras haya un único proceso servidor (sección 3.2).
2. **Reservas pendientes durante un apagado.** No se cancelan ni se rechazan: quedan Pendiente y, al
   volver el servidor, se reprograman con el tiempo que les quedaba. Si el plazo venció mientras el
   servidor estaba apagado, se resuelven apenas arranca.
3. **El comprobante no revierte la confirmación.** Se genera después de confirmar la reserva en la
   base. Si escribirlo falla (por ejemplo, disco lleno), el error se registra en la consola del
   servidor y la reserva sigue Confirmada.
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
2. **Terminación forzada entre la confirmación y el comprobante.** Si el proceso muere de golpe
   (SIGKILL o corte de energía) justo después de confirmar una reserva en la base, el comprobante
   puede no escribirse, y no se regenera.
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
| Análisis | Revisión del repositorio contra la letra y el plan de trabajo, para detectar faltantes y errores en lo ya integrado | Se discutió cada hallazgo antes de corregirlo. Invertir el orden de la baja se descartó porque rompía la garantía de SR3. Después se resolvió con la baja recuperable que propuso el informe de la sección 2.4 |
| Correcciones del informe del equipo | Implementación de las correcciones pendientes del informe de auditoría (sección 2.4) | Cada una se reprodujo y se volvió a probar con MySQL real: triggers que hacen fallar DELETE y UPDATE, usuarios heredados insertados en la base, carpeta de imágenes desordenada antes de arrancar |
| Asistencia de git | Resolución de los conflictos de un `git pull` entre los cambios locales y las fases 1 a 4 | Se verificó que el código resultante quedara idéntico al de `develop` |
| Auditoría | Revisión de todo el código por áreas (protocolo, servidor, dominio y persistencia, cliente), con subagentes de Claude Code en modo solo lectura | Cada hallazgo se contrastó con el código antes de corregirlo. Se descartaron los que no eran errores (por ejemplo, la regla de stock de la entrega 1) |
| Implementación asistida | Las correcciones de las secciones 2.2 y 2.3 | Cada cambio se compiló en Release sin advertencias y se probó contra el servidor real con MySQL en Docker: registro con ñ, reservas confirmadas, rechazadas y canceladas, comprobante, base caída con la sesión viva, reinicio con una reserva pendiente, nombres de usuario inválidos |
| Herramienta de prueba | Un cliente de prueba descartable que habla el protocolo usando `Common` (no forma parte de la entrega) | Se usó solo para ejecutar los escenarios anteriores |
| Borrador de documentación | `README.md`, `docs/protocolo.md`, los diagramas PlantUML de `docs/uml/` y este documento | Se revisaron contra el código; los diagramas se exportaron y se controlaron visualmente |

### Juan *(completar)*

*Herramientas y contexto de uso en las fases 1 a 4: configuración por entorno, migración async,
persistencia MySQL y cancelación de reservas con comprobantes.*

### Sebastián Luciardi *(completar)*

*Herramientas y contexto de uso en Docker (fase 5) y en la regresión (fase 6).*

### Auditoría H-04: revisión del equipo pendiente

**Herramienta:** Codex (OpenAI), 22 de octubre de 2026.

**Contexto:** lectura de las letras y de D6, contraste del código con Graphify y documentación,
reproducción de fallos, implementación focalizada de la baja de imágenes, creación de pruebas
aisladas, ejecución de compilación Release y escenarios MySQL/Docker, y borrador documental.
Los resultados automáticos y sus límites se detallan en 3.4.1. La revisión académica personal del
equipo y su capacidad de explicar y defender los cambios quedan pendientes; no se atribuye esta
intervención a un integrante ni se afirma una verificación humana que todavía no ocurrió.
