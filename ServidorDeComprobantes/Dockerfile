# Servidor de comprobantes (SC): mismo esquema multi-stage que el servidor principal. Se escala
# con docker compose --scale; cada contenedor firma sus comprobantes con su hostname.

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Contratos/Contratos.csproj Contratos/
COPY ServidorDeComprobantes/ServidorDeComprobantes.csproj ServidorDeComprobantes/
RUN dotnet restore ServidorDeComprobantes/ServidorDeComprobantes.csproj

# Etapa 2 - publish: el código fuente.
FROM restore AS build
COPY Common/ Common/
COPY Contratos/ Contratos/
COPY ServidorDeComprobantes/ ServidorDeComprobantes/
RUN dotnet publish ServidorDeComprobantes/ServidorDeComprobantes.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de .NET sin ASP.NET. Es un worker que solo consume RabbitMQ (y, con
# SC3 habilitado, hace POST con HttpClient, que es parte del runtime base). No expone puertos.
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app
ENV DIRECTORIO_COMPROBANTES_VENTA=/app/comprobantes-venta \
    TZ=America/Montevideo
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ServidorDeComprobantes.dll"]
