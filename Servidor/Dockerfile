FROM mcr.microsoft.com/dotnet/sdk:8.0

WORKDIR /src
COPY Common/Common.csproj Common/
COPY Servidor/Servidor.csproj Servidor/
RUN dotnet restore Servidor/Servidor.csproj

COPY Common/ Common/
COPY Servidor/ Servidor/
RUN dotnet publish Servidor/Servidor.csproj -c Release --no-restore -o /app

WORKDIR /app
ENV SERVIDOR_IP_ESCUCHA=0.0.0.0 \
    SERVIDOR_PUERTO=8080 \
    DIRECTORIO_IMAGENES=/app/imagenes \
    DIRECTORIO_COMPROBANTES=/app/comprobantes \
    TZ=America/Montevideo
EXPOSE 8080
ENTRYPOINT ["dotnet", "Servidor.dll"]
