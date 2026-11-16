# Servidor de gestión de pagos (SGP): mismo esquema multi-stage que el servidor principal.

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Contratos/Contratos.csproj Contratos/
COPY ServidorDePagos/ServidorDePagos.csproj ServidorDePagos/
RUN dotnet restore ServidorDePagos/ServidorDePagos.csproj

# Etapa 2 - publish: el código fuente y Contratos completo, que el proyecto referencia y del que
# incluye por link el .proto (§6) para generar el cliente gRPC del servidor principal.
FROM restore AS build
COPY Common/ Common/
COPY Contratos/ Contratos/
COPY ServidorDePagos/ ServidorDePagos/
RUN dotnet publish ServidorDePagos/ServidorDePagos.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de ASP.NET (API REST con Kestrel), sin SDK ni código fuente.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    TZ=America/Montevideo
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "ServidorDePagos.dll"]
