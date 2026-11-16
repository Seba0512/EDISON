# Cliente de consola del OB1/OB2: mismo esquema multi-stage que el servidor (ver Servidor/Dockerfile).

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Cliente/Cliente.csproj Cliente/
RUN dotnet restore Cliente/Cliente.csproj

# Etapa 2 - publish: el código fuente.
FROM restore AS build
COPY Common/ Common/
COPY Cliente/ Cliente/
RUN dotnet publish Cliente/Cliente.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de .NET sin ASP.NET, porque es una consola sin servidor HTTP.
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app
ENV SERVIDOR_HOST=servidor \
    SERVIDOR_PUERTO=8080 \
    DIRECTORIO_DESCARGAS=/app/descargas \
    TZ=America/Montevideo
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Cliente.dll"]
