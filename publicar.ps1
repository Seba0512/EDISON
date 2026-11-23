<#
.SYNOPSIS
Publica los 7 ejecutables de Windows del Obligatorio 3 (Release, win-x64) con su configuracion y
arma el zip del release.

.DESCRIPTION
Compila en Release para win-x64 el servidor principal, el cliente de consola, el servidor de pagos,
el servidor web de ventas (con el cliente web), el servidor de estadisticas, el servidor de
comprobantes y el cliente administrativo. Por defecto son autocontenidos: la maquina donde se
ejecuten no necesita .NET instalado, solo Docker para MySQL y RabbitMQ.

Junto a los ejecutables copia lo que hace falta para usarlos: publicacion/edison.env (la
configuracion compartida), publicacion/Iniciar.ps1 (levanta la infraestructura y cada aplicacion
con esa configuracion), publicacion/LEEME.md y los scripts de base de datos de db/.

.PARAMETER Salida
Carpeta donde se publica. Se borra y se vuelve a crear en cada corrida.

.PARAMETER Zip
Nombre del zip que se sube al GitHub Release.

.PARAMETER SinZip
Publica sin armar el zip.

.PARAMETER DependienteDelFramework
Publica sin incluir el runtime de .NET (ocupa mucho menos, pero la maquina necesita el runtime de
ASP.NET Core 8 instalado).

.EXAMPLE
.\publicar.ps1
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string]$Salida = 'publicado',

    [ValidateNotNullOrEmpty()]
    [string]$Zip = 'Edison-Obligatorio3-Release.zip',

    [switch]$SinZip,

    [switch]$DependienteDelFramework
)

$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$aplicaciones = @(
    'Servidor', 'Cliente', 'ServidorDePagos', 'ServidorWebDeVentas',
    'ServidorDeEstadisticas', 'ServidorDeComprobantes', 'ClienteAdministrativo'
)
$scriptsDeBase = @('init.sql', '02-pagos.sql', '03-estadisticas.sql', 'datos-de-prueba.sql', 'Cargar-Datos-De-Prueba.ps1')
$archivosDelPaquete = @('Iniciar.ps1', 'edison.env', 'LEEME.md')

$destino = Join-Path $raiz $Salida
$paquete = Join-Path $destino 'Edison-Obligatorio3'
$rutaZip = Join-Path $raiz $Zip
$autocontenido = -not $DependienteDelFramework

function Get-TamanoEnMB([string]$Ruta) {
    $bytes = (Get-ChildItem -LiteralPath $Ruta -Recurse -File | Measure-Object -Property Length -Sum).Sum
    return [math]::Round($bytes / 1MB, 1)
}

if (Test-Path -LiteralPath $destino) {
    Remove-Item -LiteralPath $destino -Recurse -Force
}
New-Item -ItemType Directory -Path $paquete | Out-Null

$inicio = Get-Date
foreach ($aplicacion in $aplicaciones) {
    Write-Output "Publicando $aplicacion..."
    $proyecto = Join-Path $raiz "$aplicacion\$aplicacion.csproj"
    # Sin .pdb: el zip es para ejecutar, no para depurar.
    & dotnet publish $proyecto --nologo --configuration Release --runtime win-x64 `
        --self-contained $autocontenido --output (Join-Path $paquete $aplicacion) `
        -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) {
        throw "No se pudo publicar $aplicacion (dotnet publish termino con codigo $LASTEXITCODE)."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $paquete "$aplicacion\$aplicacion.exe"))) {
        throw "La publicacion de $aplicacion no genero $aplicacion.exe."
    }
}

foreach ($archivo in $archivosDelPaquete) {
    Copy-Item -LiteralPath (Join-Path $raiz "publicacion\$archivo") -Destination $paquete
}
$carpetaDb = New-Item -ItemType Directory -Path (Join-Path $paquete 'db')
foreach ($archivo in $scriptsDeBase) {
    Copy-Item -LiteralPath (Join-Path $raiz "db\$archivo") -Destination $carpetaDb
}

$resumen = foreach ($aplicacion in $aplicaciones) {
    [pscustomobject]@{
        Aplicacion   = $aplicacion
        Ejecutable   = "$aplicacion\$aplicacion.exe"
        'Tamano (MB)' = Get-TamanoEnMB (Join-Path $paquete $aplicacion)
    }
}
$resumen | Format-Table -AutoSize | Out-String | Write-Output
Write-Output ("Carpeta publicada: {0} ({1} MB, {2})" -f $paquete, (Get-TamanoEnMB $paquete),
    $(if ($autocontenido) { 'autocontenida' } else { 'dependiente del framework' }))

if (-not $SinZip) {
    Write-Output 'Armando el zip...'
    if (Test-Path -LiteralPath $rutaZip) {
        Remove-Item -LiteralPath $rutaZip -Force
    }
    Compress-Archive -Path $paquete -DestinationPath $rutaZip -CompressionLevel Optimal
    Write-Output ("Zip del release: {0} ({1} MB)" -f $rutaZip, [math]::Round((Get-Item -LiteralPath $rutaZip).Length / 1MB, 1))
}

Write-Output ("Listo en {0:N0} s." -f ((Get-Date) - $inicio).TotalSeconds)
