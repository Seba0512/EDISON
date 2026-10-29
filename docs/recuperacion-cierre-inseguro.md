# Corrección de la recuperación tras un cierre inseguro

Se corrigió un error en el ciclo de arranque y cierre del servidor que podía impedir reintentar
la limpieza después de un fallo técnico. El cambio parte del release `Obligatorio2`, commit
`522d1c1ab01991cfb3a2de3f4a95a10ab82bcad2`.

## Error y causa

El `finally` original abarcaba la recuperación y la inicialización, pero retiraba la marca de
ejecución incluso cuando esas operaciones fallaban. Si MySQL rechazaba un DELETE, la transacción
revertía correctamente las cinco tablas, pero se perdía la señal necesaria para volver a aplicar
la política en el siguiente arranque.

Además, `ComprobantesEnDisco.BorrarTodos()` incluía la propia marca entre los archivos a eliminar.
Un fallo físico después del commit SQL solo generaba un aviso: el servidor podía seguir con la
base vacía y archivos pendientes, sin conservar la información necesaria para repetir la limpieza.

## Solución y política conservada

La corrección mantiene las clases y la transacción existentes:

- La limpieza de comprobantes excluye `.servidor-en-ejecucion`.
- Un fallo SQL conserva la marca y revierte los DELETE. El borrado físico comienza después del commit.
- Si quedan imágenes o comprobantes sin borrar, el arranque termina con error antes de aceptar clientes.
- El mensaje de limpieza completada se emite después de terminar SQL y filesystem.
- La marca se retira después de una ejecución completada y del drenaje exitoso de clientes y reservas.
- La limpieza MySQL observa el token de cierre; las fases siguientes comprueban la cancelación antes de avanzar.

`BORRAR_DATOS_TRAS_CIERRE_INSEGURO=true` permanece como valor predeterminado, de acuerdo con la
recomendación docente. Un cierre ordenado conserva los datos. Un cierre inseguro con `true`
ejecuta la limpieza en el siguiente arranque; con `false`, conserva los datos. No se modificaron
las reglas de reservas, imágenes ni comprobantes ajenas a esta coordinación.

## Estados del arranque y cierre

| Estado o transición | Marca y datos |
|---|---|
| Configuración o espera de MySQL | No se crea una marca nueva; una marca previa se conserva |
| Marca previa con borrado activado | Se ejecutan los DELETE en una transacción, sin clientes |
| Fallo SQL o cancelación antes del commit | Rollback; no comienza el borrado físico; marca conservada |
| Commit SQL y borrado físico incompleto | Base vacía, archivos pendientes, error de arranque y marca conservada |
| Recuperación completada | Se informa éxito; la marca sigue protegiendo la ejecución que comienza |
| Marca previa con borrado desactivado | Se informa conservación y continúa la inicialización habitual |
| Creación de la marca | Después de la recuperación y antes de reconciliar, reprogramar o escuchar |
| Fallo al crear la marca | Se rechaza el arranque y se conserva una señal u obstrucción existente |
| Error o cancelación posterior a crearla | Se liberan recursos y la marca permanece |
| Listener iniciado y salida ordenada | Se cancelan esperas, se cierran clientes y se drenan resoluciones |
| Drenaje completo | Se retira la marca; el siguiente arranque conserva datos |
| Drenaje excedido | Se informa error y se conserva la marca |
| Terminación forzada | No se ejecuta el finally; la marca persistida permite detectar la ejecución incompleta |

SIGTERM y SIGINT solicitan el cierre mediante su token. Durante el arranque, la espera inicial y
la limpieza MySQL lo observan. La reconciliación y reprogramación conservan sus APIs: una consulta
en curso puede tardar hasta su timeout antes de observar la cancelación. Durante la ejecución
normal, las señales inician el cierre habitual.

Las esperas de reservas usan el token de apagado. Una resolución que ya tomó el candado termina
su unidad de trabajo y se espera dentro del límite existente de tres segundos. Superar ese
límite impide declarar el cierre completo.

## Reintento después de un fallo

La marca se conserva durante todo el arranque. Si SQL ya confirmó y falla el borrado físico, no
se puede revertir la limpieza de la base: quedan la marca y los archivos pendientes. Al resolver
la causa técnica y reiniciar, se repite la política sin reconstruir manualmente la marca.

Los DELETE sobre tablas vacías y el borrado de archivos ya ausentes pueden repetirse. Como el
servidor no acepta clientes hasta terminar, no entran datos nuevos entre esos pasos. Esta
garantía mantiene el supuesto existente de una única instancia y carpetas exclusivas de Edison.
No se introdujo una tabla SQL, migración, framework ni transacción distribuida.

## Pruebas reproducibles

```powershell
dotnet restore
dotnet build -c Release --no-restore
dotnet run --project Servidor.Tests -c Release
pwsh -NoProfile -File Servidor.Tests/Probar-Docker.ps1
pwsh -NoProfile -File Servidor.Tests/Probar-Docker.ps1 -Comprobantes
pwsh -NoProfile -File Servidor.Tests/Probar-Docker.ps1 -Recuperacion
```

La opción `-Recuperacion` usa MySQL, volumen, red, imagen y directorios con un prefijo aleatorio
propio. La limpieza Docker exige la etiqueta de esa ejecución. No lee `.env` ni usa los volúmenes
de desarrollo. Los logs quedan en `datos/edison-recuperacion-<id>/`; los recursos Docker propios
se retiran en `finally` y las evidencias locales se conservan.

Para comparar el error con la versión anterior, publicar el servidor del tag en un directorio
aislado y pasarlo mediante `-ServidorReferencia <carpeta>`. La prueba inyecta un error SQL,
comprueba rollback y estado de la marca, retira el trigger y verifica el segundo arranque.
La referencia reproduce la pérdida de marca y la omisión del reintento; la corrección conserva
la marca y completa la limpieza. No se modifica el tag durante esa comparación.

## Verificación realizada

| Escenario | Resultado comprobado |
|---|---|
| Compilación Release, incluidos tests | Cero errores y cero advertencias |
| Suite local | 55 pruebas aprobadas en Windows; 49 en Linux y seis exclusivas de Windows no aplicables |
| Cierre normal | `salir` sobre PTY real, SIGTERM, SIGINT y `docker stop` retiran la marca y conservan tablas y hashes; cinco clientes reciben EOF |
| Terminación forzada con borrado activado | La marca permanece; el reinicio vacía las cinco tablas y ambas carpetas, sin una falsa recuperación pendiente posterior |
| Fallo SQL durante limpieza | Rollback completo, archivos intactos y marca conservada; al retirar el trigger, el siguiente arranque completa la limpieza |
| Fallo físico después del commit | Montajes en solo lectura impiden aceptar clientes y conservan marca y residuos; restablecer escritura permite el reintento |
| Borrado desactivado | Después de la terminación forzada se conservan SQL y archivos; un cierre seguro permite volver a `true` sin borrado accidental |
| Errores de inicialización | MySQL ausente, cancelación, fallos de creación o escritura de marca, listener y reconciliación mantienen un estado recuperable |
| Cancelación durante DELETE | SIGTERM interrumpe la consulta, revierte la transacción y mantiene la marca; el reinicio completa la operación |
| Timeout de drenaje | Una aprobación demorada impide retirar la marca y devuelve error; el siguiente arranque aplica la política |
| Regresión funcional | Registro, ABM, reservas, cancelación, imágenes por bloques, cinco clientes simultáneos y comprobantes siguen funcionando |
| Comprobantes | Regeneración con SHA-256 idéntico, sin duplicar Compra; migraciones, 20 conexiones y numeración tras reinicios y recreaciones correctas |
| Cliente de consola real | Login, consulta del historial, logout y salida contra el servidor Docker correctos |

Las consultas SQL independientes verifican usuarios, modelos, reservas, actividades y secuencias.
Los hashes de archivos se calculan desde el host. La suite local también prueba recibos y marcas
bloqueados en Windows, protección de la marca durante la limpieza y el resultado real del drenaje.

## Documentación final y límites

README y la sección 3.1 de `docs/obligatorio-2.md` describen el comportamiento corregido. Para una
revisión futura de `docs/Obligatorio2-Edison.docx`, incorporar en 5.4 (PDF publicado, pp. 27–28):

> La limpieza de comprobantes excluye la marca de ejecución. Un fallo SQL revierte la transacción
> y conserva la marca. Si SQL ya confirmó pero falla el borrado de imágenes o comprobantes, el
> servidor termina el arranque con error antes de aceptar clientes y mantiene la marca para
> repetir la limpieza en el siguiente inicio. La marca solo se retira después de completar el
> arranque, solicitar la salida ordenada y drenar clientes y resoluciones. El valor predeterminado
> de BORRAR_DATOS_TRAS_CIERRE_INSEGURO permanece en true.

En 8.1 (pp. 39–40), precisar que una orden o señal conserva los datos si se completa el cierre.
En 8.2 (p. 40), indicar que la recuperación global incompleta impide atender clientes y se
reintenta al reiniciar cuando se resuelve su causa. Exportar a un nuevo PDF de revisión sin
reemplazar los documentos publicados.

SQL y filesystem no forman una transacción conjunta. Un fallo persistente de permisos, disco
o SQL necesita que se resuelva su causa; no se promete reparar automáticamente el entorno.
La marca debe persistir en su volumen o bind mount: no es un bloqueo entre procesos ni un
journal resistente a toda pérdida física. Si falla su retiro, el servidor lo informa y el
siguiente arranque la interpreta como una ejecución incompleta. Con `true`, el borrado posterior
al cierre inseguro sigue siendo deliberado.
