<#
.SYNOPSIS
Levanta la infraestructura o una aplicacion del Obligatorio 3 con la configuracion de edison.env.

.DESCRIPTION
Infraestructura: crea (o vuelve a iniciar) MySQL y RabbitMQ en Docker, con los puertos publicados
en esta maquina. La primera vez MySQL ejecuta los scripts de db/ y crea las bases edison, pagos y
estadisticas.

Una aplicacion: le pasa como variables de entorno las claves generales de edison.env mas las que
empiezan con su nombre, y la abre en su propia ventana, con su carpeta como directorio de trabajo
(ahi quedan imagenes, comprobantes y descargas).

Servidores: abre los cinco servidores; primero el principal, porque los demas lo usan.

.EXAMPLE
.\Iniciar.ps1 Infraestructura
.\Iniciar.ps1 Servidores
.\Iniciar.ps1 Cliente
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('Infraestructura', 'Servidores', 'Servidor', 'Cliente', 'ServidorDePagos',
        'ServidorWebDeVentas', 'ServidorDeEstadisticas', 'ServidorDeComprobantes', 'ClienteAdministrativo')]
    [string]$Aplicacion,

    # Por defecto, edison.env junto a este script.
    [string]$Configuracion,

    # Ejecuta la aplicacion en esta misma ventana en lugar de abrir otra.
    [switch]$EnEstaVentana
)

$ErrorActionPreference = 'Stop'
$contenedorMysql = 'edison-release-mysql'
$contenedorRabbit = 'edison-release-rabbitmq'

# Devuelve las claves generales y, por aplicacion, las propias (Aplicacion.CLAVE=valor).
function Read-Configuracion([string]$Ruta) {
    if (-not (Test-Path -LiteralPath $Ruta)) {
        throw "No existe el archivo de configuracion $Ruta."
    }
    $generales = [ordered]@{}
    $porAplicacion = @{}
    $numero = 0
    foreach ($linea in [IO.File]::ReadAllLines($Ruta, [Text.Encoding]::UTF8)) {
        $numero++
        $texto = $linea.Trim()
        if ($texto.Length -eq 0 -or $texto.StartsWith('#')) { continue }
        $igual = $texto.IndexOf('=')
        if ($igual -lt 1) { throw "Linea $numero de ${Ruta}: se esperaba CLAVE=valor." }
        $clave = $texto.Substring(0, $igual).Trim()
        $valor = [regex]::Replace($texto.Substring($igual + 1).Trim(), '\$\{([A-Za-z0-9_]+)\}', {
                param($coincidencia)
                $nombre = $coincidencia.Groups[1].Value
                if (-not $generales.Contains($nombre)) { throw "Linea $numero de ${Ruta}: '$nombre' no esta definida antes." }
                $generales[$nombre]
            })
        $punto = $clave.IndexOf('.')
        if ($punto -lt 0) {
            $generales[$clave] = $valor
        }
        else {
            $app = $clave.Substring(0, $punto)
            if (-not $porAplicacion.ContainsKey($app)) { $porAplicacion[$app] = [ordered]@{} }
            $porAplicacion[$app][$clave.Substring($punto + 1)] = $valor
        }
    }
    return @{ Generales = $generales; PorAplicacion = $porAplicacion }
}

function Wait-Puerto([int]$Puerto, [string]$Descripcion, [int]$Segundos) {
    $limite = (Get-Date).AddSeconds($Segundos)
    while ((Get-Date) -lt $limite) {
        $cliente = New-Object Net.Sockets.TcpClient
        try {
            if ($cliente.ConnectAsync('127.0.0.1', $Puerto).Wait(1000) -and $cliente.Connected) { return }
        }
        catch { }
        finally { $cliente.Dispose() }
        Start-Sleep -Seconds 1
    }
    throw "$Descripcion no respondio en el puerto $Puerto despues de $Segundos s."
}

# Docker Desktop acepta conexiones en el puerto publicado aunque el servicio todavía no escuche, así
# que la disponibilidad se pregunta dentro del contenedor (los mismos chequeos del compose).
function Wait-Contenedor([string]$Nombre, [string]$Chequeo, [string]$Descripcion, [int]$Segundos) {
    # En Windows PowerShell 5.1, con Stop, cualquier línea de stderr de un comando nativo corta el
    # script aunque esté redirigida. Acá se decide por el código de salida.
    $ErrorActionPreference = 'Continue'
    $limite = (Get-Date).AddSeconds($Segundos)
    while ((Get-Date) -lt $limite) {
        & docker exec $Nombre sh -c $Chequeo *> $null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 2
    }
    throw "$Descripcion no quedo disponible despues de $Segundos s (ver: docker logs $Nombre)."
}

# Los secretos van en un archivo temporal (--env-file) y no en la linea de comandos.
# El motivo es la primera linea de error (stderr); docker run puede escribir antes el id del contenedor.
function Get-MotivoDocker($Salida) {
    $errores = @($Salida | Where-Object { $_ -is [Management.Automation.ErrorRecord] })
    if ($errores.Count -gt 0) { $Salida = $errores }
    $lineas = @($Salida | ForEach-Object { "$_".Trim() } | Where-Object { $_ -and $_ -notlike 'Run *--help*' })
    if ($lineas.Count -eq 0) { return 'sin detalle' }
    return $lineas[0]
}

# Un puerto ocupado por otro programa es el error más probable en una máquina ajena.
$ayudaPuertos = 'Si un puerto esta ocupado por otro programa, cambie MYSQL_PUERTO, RABBITMQ_PUERTO o RABBITMQ_PANEL_PUERTO en edison.env y vuelva a ejecutar.'

function Start-Contenedor([string]$Nombre, [hashtable]$Variables, [string[]]$Argumentos) {
    $ErrorActionPreference = 'Continue'
    $existente = & docker ps -a --filter "name=^$Nombre$" --format '{{.Status}}' 2> $null
    if ($LASTEXITCODE -ne 0) { throw 'Docker no responde. Inicie Docker Desktop y vuelva a intentar.' }
    # Un contenedor que quedo en Created nunca llego a arrancar (por ejemplo, por un puerto ocupado):
    # se descarta y se vuelve a crear, asi toma los puertos actuales de edison.env.
    if ($existente -like 'Created*') {
        & docker rm -f $Nombre *> $null
        $existente = $null
    }
    if ($existente) {
        if ($existente -notlike 'Up*') {
            $salida = & docker start $Nombre 2>&1
            if ($LASTEXITCODE -ne 0) {
                throw "No se pudo iniciar el contenedor ${Nombre}: $(Get-MotivoDocker $salida). $ayudaPuertos Si cambio un puerto, borre antes el contenedor: docker rm -f $Nombre"
            }
        }
        Write-Output "Contenedor $Nombre iniciado."
        return
    }
    $archivo = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllLines($archivo, [string[]]($Variables.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }))
        $salida = & docker run -d --name $Nombre --env-file $archivo @Argumentos 2>&1
        if ($LASTEXITCODE -ne 0) {
            # Docker deja el contenedor creado aunque no haya podido publicar el puerto: se borra para
            # que el proximo intento lo cree de nuevo con la configuracion corregida.
            & docker rm -f $Nombre *> $null
            throw "No se pudo crear el contenedor ${Nombre}: $(Get-MotivoDocker $salida). $ayudaPuertos"
        }
    }
    finally {
        Remove-Item -LiteralPath $archivo -Force -ErrorAction SilentlyContinue
    }
    Write-Output "Contenedor $Nombre creado."
}

function Start-Infraestructura($Config) {
    $g = $Config.Generales
    $db = Join-Path $PSScriptRoot 'db'
    Start-Contenedor $contenedorMysql @{
        MYSQL_ROOT_PASSWORD = $g['MYSQL_ROOT_PASSWORD']; MYSQL_DATABASE = 'edison'
        MYSQL_USER = 'edison'; MYSQL_PASSWORD = $g['MYSQL_PASSWORD']
    } @('-p', "$($g['MYSQL_PUERTO']):3306", '-v', "${contenedorMysql}:/var/lib/mysql",
        '-v', "$(Join-Path $db 'init.sql'):/docker-entrypoint-initdb.d/init.sql:ro",
        '-v', "$(Join-Path $db '02-pagos.sql'):/docker-entrypoint-initdb.d/02-pagos.sql:ro",
        '-v', "$(Join-Path $db '03-estadisticas.sql'):/docker-entrypoint-initdb.d/03-estadisticas.sql:ro",
        'mysql:8.4')
    # Nombre de nodo fijo: RabbitMQ guarda colas y mensajes durables por nodo.
    Start-Contenedor $contenedorRabbit @{
        RABBITMQ_DEFAULT_USER = $g['RABBITMQ_USUARIO']; RABBITMQ_DEFAULT_PASS = $g['RABBITMQ_CLAVE']
    } @('--hostname', 'edison-rabbit', '-p', "$($g['RABBITMQ_PUERTO']):5672",
        '-p', "$($g['RABBITMQ_PANEL_PUERTO']):15672", '-v', "${contenedorRabbit}:/var/lib/rabbitmq",
        'rabbitmq:3.13-management')
    # La primera vez MySQL tarda en crear las bases: mientras tanto no atiende por TCP y la consulta
    # a una tabla del OB3 falla. Sin comillas dobles: Windows PowerShell 5.1 no las escapa al pasarle
    # argumentos a un comando nativo y el chequeo llegaría partido.
    Wait-Contenedor $contenedorMysql ('MYSQL_PWD=$MYSQL_PASSWORD mysql --protocol=TCP -h 127.0.0.1 -u edison ' +
        "-e 'SELECT 1 FROM edison.ventas LIMIT 0; SELECT 1 FROM pagos.pagos LIMIT 0; SELECT 1 FROM estadisticas.ventas LIMIT 0;'") 'MySQL' 240
    Wait-Contenedor $contenedorRabbit 'rabbitmq-diagnostics -q check_port_connectivity' 'RabbitMQ' 120
    Write-Output "MySQL en el puerto $($g['MYSQL_PUERTO']) y RabbitMQ en $($g['RABBITMQ_PUERTO']) (panel: http://localhost:$($g['RABBITMQ_PANEL_PUERTO']))."
}

function Start-Aplicacion($Config, [string]$Nombre, [bool]$MismaVentana) {
    $carpeta = Join-Path $PSScriptRoot $Nombre
    $ejecutable = Join-Path $carpeta "$Nombre.exe"
    if (-not (Test-Path -LiteralPath $ejecutable)) { throw "No se encuentra $ejecutable." }

    $variables = [ordered]@{}
    foreach ($par in $Config.Generales.GetEnumerator()) { $variables[$par.Key] = $par.Value }
    if ($Config.PorAplicacion.ContainsKey($Nombre)) {
        foreach ($par in $Config.PorAplicacion[$Nombre].GetEnumerator()) { $variables[$par.Key] = $par.Value }
    }

    # El proceso hijo hereda el entorno: se fija, se lanza y se restaura, para no dejar las
    # variables en la consola de quien ejecuto el script.
    $anteriores = @{}
    foreach ($clave in $variables.Keys) {
        $anteriores[$clave] = [Environment]::GetEnvironmentVariable($clave, 'Process')
        [Environment]::SetEnvironmentVariable($clave, $variables[$clave], 'Process')
    }
    try {
        if ($MismaVentana) {
            Push-Location -LiteralPath $carpeta
            try { & $ejecutable } finally { Pop-Location }
        }
        else {
            Start-Process -FilePath $ejecutable -WorkingDirectory $carpeta | Out-Null
            Write-Output "$Nombre abierto en otra ventana."
        }
    }
    finally {
        foreach ($clave in $anteriores.Keys) {
            [Environment]::SetEnvironmentVariable($clave, $anteriores[$clave], 'Process')
        }
    }
}

# En Windows PowerShell 5.1, $PSScriptRoot todavía está vacío en los valores por defecto de param().
if (-not $Configuracion) { $Configuracion = Join-Path $PSScriptRoot 'edison.env' }
$config = Read-Configuracion $Configuracion
switch ($Aplicacion) {
    'Infraestructura' { Start-Infraestructura $config }
    'Servidores' {
        Start-Aplicacion $config 'Servidor' $false
        Wait-Puerto ([int]$config.PorAplicacion['Servidor']['SERVIDOR_PUERTO_GRPC']) 'El servidor principal' 120
        foreach ($nombre in 'ServidorDePagos', 'ServidorWebDeVentas', 'ServidorDeEstadisticas', 'ServidorDeComprobantes') {
            Start-Aplicacion $config $nombre $false
        }
        Write-Output 'Cliente web: http://localhost:8081'
    }
    default { Start-Aplicacion $config $Aplicacion ([bool]$EnEstaVentana) }
}
