FROM mcr.microsoft.com/dotnet/sdk:8.0

WORKDIR /src
COPY Common/Common.csproj Common/
COPY Cliente/Cliente.csproj Cliente/
RUN dotnet restore Cliente/Cliente.csproj

COPY Common/ Common/
COPY Cliente/ Cliente/
RUN dotnet publish Cliente/Cliente.csproj -c Release --no-restore -o /app

WORKDIR /app
ENV SERVIDOR_HOST=servidor \
    SERVIDOR_PUERTO=8080 \
    DIRECTORIO_DESCARGAS=/app/descargas \
    TZ=America/Montevideo
ENTRYPOINT ["dotnet", "Cliente.dll"]
