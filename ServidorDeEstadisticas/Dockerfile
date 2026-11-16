# Servidor de estadísticas (SEC): mismo esquema multi-stage que el servidor principal.

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Contratos/Contratos.csproj Contratos/
COPY ServidorDeEstadisticas/ServidorDeEstadisticas.csproj ServidorDeEstadisticas/
RUN dotnet restore ServidorDeEstadisticas/ServidorDeEstadisticas.csproj

# Etapa 2 - publish: el código fuente y Contratos completo (eventos, topología y el .proto).
FROM restore AS build
COPY Common/ Common/
COPY Contratos/ Contratos/
COPY ServidorDeEstadisticas/ ServidorDeEstadisticas/
RUN dotnet publish ServidorDeEstadisticas/ServidorDeEstadisticas.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de ASP.NET (Kestrel con gRPC h2c), sin SDK. El 5003 es el mismo puerto
# que se usa fuera de Docker, así el cliente administrativo apunta igual en los dos casos.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=5003 \
    TZ=America/Montevideo
COPY --from=build /app/publish .
EXPOSE 5003
ENTRYPOINT ["dotnet", "ServidorDeEstadisticas.dll"]
