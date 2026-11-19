# Servidor principal: build multi-stage (lo exige la letra). Tres etapas para que cada capa se
# rehaga solo cuando cambia lo que contiene. Contexto de build: la raíz del repositorio.

# Etapa 1 - restore: solo los .csproj. Esta capa queda en caché mientras no cambien las
# dependencias, así cambiar un .cs no vuelve a descargar paquetes NuGet. Contratos trae los .proto
# de gRPC, los eventos de la outbox y la firma del webhook de pagos (§9.4).
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Contratos/Contratos.csproj Contratos/
COPY Servidor/Servidor.csproj Servidor/
RUN dotnet restore Servidor/Servidor.csproj

# Etapa 2 - publish: el código fuente. Se rehace solo si cambia el código.
FROM restore AS build
COPY Common/ Common/
COPY Contratos/ Contratos/
COPY Servidor/ Servidor/
RUN dotnet publish Servidor/Servidor.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: solo el runtime de ASP.NET y los binarios publicados; sin SDK, código fuente ni
# caché de NuGet. Es aspnet y no runtime porque Kestrel (gRPC y webhook) necesita el framework de
# ASP.NET Core (trampa 8). ASPNETCORE_HTTP_PORTS va vacío: la imagen trae 8080, que acá es el
# protocolo TCP propio, y Kestrel solo escucha en los puertos que fija el servidor.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS= \
    SERVIDOR_IP_ESCUCHA=0.0.0.0 \
    SERVIDOR_PUERTO=8080 \
    SERVIDOR_PUERTO_GRPC=5001 \
    SERVIDOR_PUERTO_WEBHOOK=5002 \
    DIRECTORIO_IMAGENES=/app/imagenes \
    DIRECTORIO_COMPROBANTES=/app/comprobantes \
    TZ=America/Montevideo
COPY --from=build /app/publish .
# 8080: protocolo TCP propio (OB1/OB2). 5001: gRPC h2c. 5002: webhook de pagos.
EXPOSE 8080 5001 5002
ENTRYPOINT ["dotnet", "Servidor.dll"]
