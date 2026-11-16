# Servidor web de ventas: mismo esquema multi-stage que el servidor principal.

# Etapa 1 - restore: solo los .csproj, capa en caché mientras no cambien las dependencias.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS restore
WORKDIR /src
COPY Common/Common.csproj Common/
COPY Contratos/Contratos.csproj Contratos/
COPY ServidorWebDeVentas/ServidorWebDeVentas.csproj ServidorWebDeVentas/
RUN dotnet restore ServidorWebDeVentas/ServidorWebDeVentas.csproj

# Etapa 2 - publish: el código fuente (incluido wwwroot, que publish copia a la salida).
FROM restore AS build
COPY Common/ Common/
COPY Contratos/ Contratos/
COPY ServidorWebDeVentas/ ServidorWebDeVentas/
RUN dotnet publish ServidorWebDeVentas/ServidorWebDeVentas.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# Etapa 3 - final: runtime de ASP.NET (REST, archivos estáticos y WebSocket), sin SDK.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    TZ=America/Montevideo
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "ServidorWebDeVentas.dll"]
