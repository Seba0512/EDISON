# 5. Docker y multi-stage

> Parte de Sebastián Luciardi del capítulo 5. Acá están la medición single-stage contra
> multi-stage del servidor principal (lo exige la letra) y la prueba de escalado de comprobantes.
> La descripción de cada Dockerfile y del `docker-compose.yml` se completa al unir los capítulos.

## 5.x Por qué multi-stage: medición del servidor principal

La letra pide que el servidor principal use un build multi-stage y que se justifique con números
concretos por qué puede ser mejor que un single-stage. Para eso se construyeron dos imágenes del
mismo código y se midieron en la misma máquina.

### Las dos variantes

| | Single-stage (`Servidor/Dockerfile.single-stage`) | Multi-stage (`Servidor/Dockerfile`) |
|---|---|---|
| Imagen base final | `mcr.microsoft.com/dotnet/sdk:8.0` | `mcr.microsoft.com/dotnet/aspnet:8.0` |
| Etapas | Una: restaura, publica y ejecuta en la misma imagen | Tres: `restore` (solo los `.csproj`), `build` (código y `dotnet publish`) y `final` (solo el runtime y los binarios publicados) |
| Qué queda en la imagen | SDK, código fuente, caché de NuGet, `obj/` y los binarios | Runtime de ASP.NET Core y los binarios publicados |

Las dos copian primero los `.csproj` y hacen `dotnet restore` antes de copiar el código. Así la
comparación aísla el efecto de las etapas: la única diferencia es con qué se queda la imagen final.
El single-stage es el Dockerfile del OB2 con `Contratos` y los puertos nuevos. No lo usa Compose:
existe solo para poder repetir la medición.

### Resultados

Medido el 20/11/2026 en Windows 11 con Docker Desktop (motor 29.9.3, BuildKit), SDK 8.0.427 y
runtime de ASP.NET Core 8.0.34. Las imágenes base ya estaban descargadas, así que los tiempos no
incluyen bajarlas.

| Métrica | Single-stage | Multi-stage | Diferencia | Cómo se midió |
|---|---|---|---|---|
| Tamaño de la imagen en disco | 1.561 MB | 327 MB | **−79 %** | `docker image inspect --format '{{.Size}}'` |
| Tamaño para transferir (comprimida) | 461 MB | 93 MB | **−80 %** | `docker save <imagen> \| gzip -1 \| wc -c` |
| Capas del sistema de archivos | 21 | 8 | −13 capas | `docker image inspect --format '{{len .RootFS.Layers}}'` |
| Pasos en el historial | 28 | 14 | −14 pasos | `docker history -q <imagen> \| wc -l` |
| SDK de .NET dentro de la imagen | sí (1 SDK) | no | | `docker run --rm --entrypoint sh <imagen> -c 'dotnet --list-sdks'` |
| Código fuente dentro de la imagen | sí (67 archivos `.cs` en `/src`) | no (`/src` no existe) | | `find /src -name '*.cs'` dentro del contenedor |
| Caché de NuGet dentro de la imagen | 138 MB | no | | `du -sm /root/.nuget` dentro del contenedor |
| Build en frío (`--no-cache`), 2 corridas | 41,0 s y 60,7 s | 26,1 s y 47,4 s | multi más rápido en las dos | `docker build --no-cache`, cronometrado |
| Build sin cambios (todo en caché) | 2,5 s | 2,9 s | igual | `docker build`, cronometrado |
| Build tras cambiar un `.cs`, 3 corridas | 29,0 s, 14,9 s y 14,3 s | 14,8 s, 13,5 s y 14,2 s | prácticamente igual | Se agrega un comentario a `Servidor/Program.cs`, `docker build` y se revierte |

Las dos imágenes arrancan el mismo `Servidor.dll`. En el multi-stage la capa propia de la
aplicación pesa 3,6 MB; el resto es la imagen `aspnet:8.0`.

### Qué muestran los números

- **Tamaño y transferencia.** La imagen final baja de 1,56 GB a 327 MB, y lo que viaja comprimido
  al bajarla en otra máquina baja de 461 MB a 93 MB. Eso se nota al preparar la máquina del
  laboratorio para la defensa o si las imágenes se subieran a un registro como Docker Hub.
- **Superficie de ataque.** La imagen que ejecuta el servidor no tiene compilador, SDK, código
  fuente ni la caché de paquetes. Si alguien entra al contenedor no encuentra herramientas para
  compilar ni el código del servidor.
- **Menos capas.** 8 capas contra 21: menos para descargar, guardar y verificar.
- **Tiempo de build.** El build en frío fue más rápido con multi-stage en las dos corridas, porque
  BuildKit no tiene que exportar como imagen final las capas del SDK y del código. Con caché, en
  cambio, no hay diferencia: lo que hace rápido el build tras cambiar un `.cs` (unos 14 s contra
  cerca de 45 s en frío) es haber separado el `restore` del código, y las dos variantes lo hacen.
  Por eso el orden de los `COPY` es parte del diseño del Dockerfile: primero los `.csproj`, después
  el código.
- **Separación build/runtime.** La etapa `build` se puede reutilizar para otras tareas (por
  ejemplo, correr las pruebas) sin que nada de eso llegue a la imagen que se ejecuta.

Los tiempos varían entre corridas por la carga de la máquina, como muestra la diferencia entre la
primera y la segunda corrida en frío. Los tamaños, las capas y el contenido no dependen de eso.

### Cómo repetir la medición

Desde la raíz del repositorio:

```powershell
docker build -f Servidor/Dockerfile.single-stage -t edison-servidor:single .
docker build -f Servidor/Dockerfile -t edison-servidor:multi .
docker image ls edison-servidor
docker history edison-servidor:multi
Measure-Command { docker build --no-cache -f Servidor/Dockerfile -t edison-servidor:multi . }
```

## 5.y Escalar los comprobantes de venta (SC2)

El servicio `comprobantes` no tiene `container_name` ni `ports` en el `docker-compose.yml`, así que
Compose puede levantar varias réplicas sin choques de nombre ni de puerto:

```powershell
docker compose up -d --scale comprobantes=3
```

Las tres réplicas consumen la misma cola durable `comprobantes.ventas` (consumidores competidores).
Cada una tiene `prefetch = 1` y confirma el mensaje a mano después de escribir el comprobante: una
instancia ocupada no acapara mensajes y, si se cae antes de confirmar, RabbitMQ le entrega ese
mensaje a otra. El archivo se escribe de forma atómica y se nombra con el id de la venta, así que
procesar dos veces la misma venta no deja un segundo comprobante.

### Prueba realizada (20/11/2026)

Con `COMPROBANTES_DEMORA_SEGUNDOS=8` para que cada comprobante tarde lo suficiente como para ver el
reparto:

1. `docker compose up -d --scale comprobantes=3`.
2. Se pagaron 6 reservas confirmadas desde la web, una atrás de otra. El servidor de pagos acreditó
   las 6 y el servidor principal publicó 6 eventos `venta.registrada`.
3. Con las tres instancias trabajando (la cola mostraba 3 mensajes listos, 3 sin confirmar y 3
   consumidores) se mató una réplica a mitad de su comprobante: `docker kill` sobre
   `comprobantes-2`, que terminó con código 137 sin llegar a confirmar.
4. La cola pasó enseguida a 2 consumidores y la venta que tenía la réplica caída volvió a estar
   disponible para las otras dos.

Resultado, según el campo "Generado por" de cada comprobante y el registro de cada réplica:

| Réplica | Comprobantes generados | Momento |
|---|---|---|
| `comprobantes-1` | 3 | 1.ª, 2.ª y 3.ª tanda (a los 8, 16 y 24 s) |
| `comprobantes-2` (matada) | 0 | Se cayó a mitad del primero, sin confirmarlo |
| `comprobantes-3` | 3 | 1.ª, 2.ª y 3.ª tanda |

Quedaron los 6 comprobantes, uno por venta, sin duplicados ni pérdidas. Con tres réplicas el trabajo
se reparte de a tres por tanda. Al caer una, las dos que quedan absorben su mensaje y el lote
termina en una tanda más.
