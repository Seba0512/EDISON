# Cliente administrativo (CA): mismo esquema multi-stage que el servidor principal.

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY ClienteAdministrativo/ClienteAdministrativo.csproj ClienteAdministrativo/
RUN dotnet restore ClienteAdministrativo/ClienteAdministrativo.csproj

# Etapa 2 - publish: el código fuente y los .proto, que el proyecto incluye por link desde
# Contratos/Protos (§6) para generar los clientes gRPC.
FROM restore AS build
COPY Common/ Common/
COPY Contratos/Protos/ Contratos/Protos/
COPY ClienteAdministrativo/ ClienteAdministrativo/
RUN dotnet publish ClienteAdministrativo/ClienteAdministrativo.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de .NET sin ASP.NET (el cliente gRPC usa HttpClient del runtime base).
# Dentro de la red del Compose los servidores se nombran por servicio; fuera de Docker valen los
# valores por defecto localhost del programa.
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app
ENV ESTADISTICAS_URL=http://estadisticas:5003 \
    PRINCIPAL_GRPC_URL=http://servidor:5001 \
    TZ=America/Montevideo
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ClienteAdministrativo.dll"]
