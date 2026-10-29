param([switch]$Comprobantes, [switch]$Recuperacion, [string]$ServidorReferencia)
$ErrorActionPreference = 'Stop'
$raiz = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$nombrePrueba = if ($Recuperacion) { 'edison-recuperacion-' } elseif ($Comprobantes) { 'edison-comprobantes-' } else { 'edison-h04-' }
$prefijo = $nombrePrueba + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$mysql = $prefijo + '-mysql'
$servidor = $prefijo + '-servidor'
$imagen = $prefijo + ':prueba'
$datos = Join-Path $raiz ('datos\' + $prefijo)
$imagenes = Join-Path $datos 'imagenes'
$directorioComprobantes = Join-Path $datos 'comprobantes'
$initDePrueba = Join-Path $raiz 'db\init.sql'
$publicado = Join-Path $datos 'publicado'
$permisos = Join-Path $datos 'permisos'
$trabajo = Join-Path $datos 'trabajo'
$salidaLog = Join-Path $datos 'salida.log'
$variables = @{}
foreach ($nombre in @('H04_AISLADO', 'H04_MYSQL', 'H04_DIRECTORIO')) {
    $variables[$nombre] = [Environment]::GetEnvironmentVariable($nombre, 'Process')
}
$redCreada = $false
$volumenCreado = $false
$imagenCreada = $false
$mysqlCreado = $false
$servidorCreado = $false

function DockerExigir([string[]]$Argumentos) {
    & docker @Argumentos 2>&1 | Tee-Object -FilePath $salidaLog -Append
    if ($LASTEXITCODE -ne 0) { throw ('Docker falló: ' + $Argumentos[0]) }
}
function DotnetExigir([string[]]$Argumentos) {
    & dotnet @Argumentos 2>&1 | Tee-Object -FilePath $salidaLog -Append
    if ($LASTEXITCODE -ne 0) { throw ('dotnet falló: ' + $Argumentos[0]) }
}
function MigrarMysql([string]$Archivo) {
    foreach ($intento in 1..2) {
        Get-Content -LiteralPath (Join-Path $raiz ('db\migrations\' + $Archivo)) -Raw |
            & docker exec -i -e MYSQL_PWD=h04_solo_pruebas $mysql mysql -u root 2>&1 |
            Tee-Object -FilePath $salidaLog -Append
        if ($LASTEXITCODE -ne 0) { throw "Falló la migración aislada en el intento $intento" }
    }
}
function CrearMysql {
    $null = DockerExigir -Argumentos @('run', '-d', '--name', $mysql, '--label', "prueba=$prefijo", '--network', $prefijo,
        '--network-alias', 'mysql', '-p', '127.0.0.1::3306', '-e', 'MYSQL_ROOT_PASSWORD=h04_solo_pruebas', '-e', 'MYSQL_DATABASE=edison',
        '--mount', "type=volume,source=$mysql,target=/var/lib/mysql", '--mount',
        ('type=bind,source=' + $initDePrueba + ',target=/docker-entrypoint-initdb.d/init.sql,readonly'), 'mysql:8.4')
    $script:mysqlCreado = $true
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $listo = $false
    while (-not $listo -and $reloj.Elapsed.TotalSeconds -lt 90) {
        & docker exec -e MYSQL_PWD=h04_solo_pruebas $mysql mysql --protocol=TCP -h 127.0.0.1 -u root -e 'SELECT 1 FROM edison.modelos LIMIT 0' 2>$null
        $listo = $LASTEXITCODE -eq 0
        if (-not $listo) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $listo) { throw 'MySQL de prueba no quedó disponible' }
    $puerto = ((DockerExigir -Argumentos @('port', $mysql, '3306')) -split ':')[-1].Trim()
    $env:H04_MYSQL = "Server=127.0.0.1;Port=$puerto;Database=edison;User=root;Password=h04_solo_pruebas;CharSet=utf8mb4;ConnectionTimeout=5;DefaultCommandTimeout=10"
}
function CrearServidor {
    $null = DockerExigir -Argumentos @('run', '-d', '--name', $servidor, '--label', "prueba=$prefijo", '--network', $prefijo,
        '-p', '127.0.0.1::8080', '-e', 'MYSQL_CADENA_CONEXION=Server=mysql;Database=edison;User=root;Password=h04_solo_pruebas',
        '-e', 'PLAZO_RESERVA_SEGUNDOS=86400', '--mount', "type=bind,source=$imagenes,target=/app/imagenes",
        '--mount', "type=bind,source=$directorioComprobantes,target=/app/comprobantes", $imagen)
    $script:servidorCreado = $true
}
function VerificarServidor {
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $listo = $false
    while (-not $listo -and $reloj.Elapsed.TotalSeconds -lt 40) {
        # Docker puede publicar el puerto antes de que .NET escuche. Verificar una operación real
        # evita tomar un log anterior como readiness después de restart. El puerto puede cambiar.
        $puerto = ((DockerExigir -Argumentos @('port', $servidor, '8080')) -split ':')[-1].Trim()
        $salida = & dotnet (Join-Path $publicado 'Servidor.Tests.dll') '--verificar-docker' $puerto 2>&1
        $listo = $LASTEXITCODE -eq 0
        $salida | Tee-Object -FilePath $salidaLog -Append
        if (-not $listo) {
            if (($salida -join "`n") -notmatch 'ConexionCerradaException|SocketException|OperationCanceledException') {
                throw 'Falló una comprobación funcional del servidor; no se reintenta'
            }
            Start-Sleep -Milliseconds 500
        }
    }
    if (-not $listo) {
        DockerExigir -Argumentos @('inspect', '--format', '{{json .State}}', $servidor)
        DockerExigir -Argumentos @('logs', '--timestamps', $servidor)
        throw 'Servidor de prueba no arrancó'
    }
    if ($Comprobantes) {
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-verificar')
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-numeracion-reinicio')
    }
}
function QuitarPropio([string]$Nombre) {
    $etiqueta = DockerExigir -Argumentos @('inspect', '--format', '{{index .Config.Labels "prueba"}}', $Nombre)
    if ($etiqueta -ne $prefijo) { throw 'Se impidió quitar un contenedor ajeno a esta ejecución' }
    $null = DockerExigir -Argumentos @('rm', '-f', $Nombre)
}

Push-Location -LiteralPath $raiz
try {
    if (Test-Path -LiteralPath $datos) { throw 'El directorio de pruebas ya existe' }
    if (@(docker ps -a --format '{{.Names}}') -contains $mysql -or @(docker ps -a --format '{{.Names}}') -contains $servidor) { throw 'Nombre de contenedor ya existente' }
    if (@(docker volume ls --format '{{.Name}}') -contains $mysql -or @(docker network ls --format '{{.Name}}') -contains $prefijo) { throw 'Nombre de volumen o red ya existente' }
    $null = New-Item -ItemType Directory -Path $imagenes, $directorioComprobantes, $permisos, $trabajo
    Start-Transcript -LiteralPath (Join-Path $datos 'ejecucion.log') | Out-Null
    Write-Output "Entorno aislado: $prefijo"
    DotnetExigir -Argumentos @('build', '-c', 'Release')
    DotnetExigir -Argumentos @('publish', 'Servidor.Tests/Servidor.Tests.csproj', '-c', 'Release', '-o', $publicado)
    DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'))
    $null = DockerExigir -Argumentos @('network', 'create', '--label', "prueba=$prefijo", $prefijo)
    $redCreada = $true
    $null = DockerExigir -Argumentos @('volume', 'create', '--label', "prueba=$prefijo", $mysql)
    $volumenCreado = $true
    if ($Comprobantes) {
        # Esquema anterior con datos persistidos: init.sql no se ejecuta otra vez al recrear el volumen.
        $initDePrueba = Join-Path $datos 'init-anterior.sql'
        $esquema = Get-Content -LiteralPath (Join-Path $raiz 'db\init.sql') -Raw
        $esquema = [regex]::Replace($esquema, '(?m)^\s*(precio_aprobado|fecha_aprobacion|numero_comprobante)\b[^\r\n]*\r?\n', '')
        $esquema = [regex]::Replace($esquema, '(?m)^\s*UNIQUE KEY uq_reservas_comprobante[^\r\n]*\r?\n', '')
        $esquema = [regex]::Replace($esquema, '(?s)CREATE TABLE IF NOT EXISTS secuencias_comprobantes \(.*?;\r?\n', '')
        [IO.File]::WriteAllText($initDePrueba, $esquema, [Text.UTF8Encoding]::new($false))
    }
    CrearMysql
    $env:H04_AISLADO = 'SI'
    $env:H04_DIRECTORIO = $imagenes
    if ($Comprobantes) {
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-legacy')
        MigrarMysql '001_datos_de_aprobacion.sql'
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-pre-numeracion')
        MigrarMysql '002_numeracion_comprobantes.sql'
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-migracion')
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-mysql')
    }
    DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--mysql')
    DockerExigir -Argumentos @('build', '-f', 'Servidor/Dockerfile', '-t', $imagen, '.')
    $imagenCreada = $true

    if ($Recuperacion) {
        . (Join-Path $PSScriptRoot 'Probar-Recuperacion.ps1')
        ProbarRecuperacion
        return
    }

    # Mismo ejecutable en Linux nativo y sobre el filesystem del bind mount.
    DockerExigir -Argumentos @('run', '--rm', '--label', "prueba=$prefijo", '--network', 'none', '--entrypoint', 'dotnet',
        '--mount', "type=bind,source=$publicado,target=/pruebas,readonly", $imagen, '/pruebas/Servidor.Tests.dll')
    DockerExigir -Argumentos @('run', '--rm', '--label', "prueba=$prefijo", '--network', 'none', '--entrypoint', 'dotnet',
        '--mount', "type=bind,source=$publicado,target=/pruebas,readonly", '--mount', "type=bind,source=$trabajo,target=/trabajo",
        '-w', '/trabajo', $imagen, '/pruebas/Servidor.Tests.dll')

    foreach ($archivo in @('permiso.jpg', 'descartar.jpg.baja', 'restaurar.jpg.baja')) {
        [IO.File]::WriteAllText((Join-Path $permisos $archivo), 'copia exclusiva de prueba H04')
    }
    DockerExigir -Argumentos @('run', '--rm', '--label', "prueba=$prefijo", '--network', 'none', '--entrypoint', 'dotnet',
        '-e', 'H04_AISLADO=SI', '-e', 'H04_DIRECTORIO=/permisos', '--mount', "type=bind,source=$publicado,target=/pruebas,readonly",
        '--mount', "type=bind,source=$permisos,target=/permisos,readonly", $imagen, '/pruebas/Servidor.Tests.dll', '--permisos')

    if ($Comprobantes) {
        DockerExigir -Argumentos @('run', '--rm', '--label', "prueba=$prefijo", '--network', 'none', '--entrypoint', 'dotnet',
            '-e', 'H04_AISLADO=SI', '-e', 'H04_DIRECTORIO=/permisos', '--mount', "type=bind,source=$publicado,target=/pruebas,readonly",
            '--mount', "type=bind,source=$permisos,target=/permisos,readonly", $imagen, '/pruebas/Servidor.Tests.dll', '--comprobantes-permisos')
        DockerExigir -Argumentos @('run', '--rm', '--label', "prueba=$prefijo", '--network', $prefijo, '--entrypoint', 'dotnet',
            '-e', 'H04_AISLADO=SI', '-e', 'H04_DIRECTORIO=/precision/imagenes',
            '-e', 'H04_MYSQL=Server=mysql;Database=edison;User=root;Password=h04_solo_pruebas',
            '--mount', "type=bind,source=$publicado,target=/pruebas,readonly", $imagen, '/pruebas/Servidor.Tests.dll', '--comprobantes-precision')
        DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-sembrar')
    }
    DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--sembrar-docker')
    CrearServidor
    VerificarServidor
    $null = DockerExigir -Argumentos @('restart', '-t', '20', $servidor)
    VerificarServidor
    $null = DockerExigir -Argumentos @('stop', '-t', '20', $servidor)
    QuitarPropio -Nombre $servidor
    $servidorCreado = $false
    if ($Comprobantes) { DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--comprobantes-quitar') }
    $null = DockerExigir -Argumentos @('stop', '-t', '30', $mysql)
    QuitarPropio -Nombre $mysql
    $mysqlCreado = $false
    CrearMysql
    CrearServidor
    VerificarServidor
    Write-Output 'PASS | I12 reinicio y recreación de MySQL y servidor conservan volumen y bind mounts'
    DockerExigir -Argumentos @('logs', $servidor)
}
finally {
    try {
        if ($servidorCreado) { QuitarPropio -Nombre $servidor }
        if ($mysqlCreado) { QuitarPropio -Nombre $mysql }
        if ($volumenCreado) {
            $etiqueta = DockerExigir -Argumentos @('volume', 'inspect', '--format', '{{index .Labels "prueba"}}', $mysql)
            if ($etiqueta -ne $prefijo) { throw 'Volumen ajeno a esta prueba' }
            $null = DockerExigir -Argumentos @('volume', 'rm', $mysql)
        }
        if ($redCreada) {
            $etiqueta = DockerExigir -Argumentos @('network', 'inspect', '--format', '{{index .Labels "prueba"}}', $prefijo)
            if ($etiqueta -ne $prefijo) { throw 'Red ajena a esta prueba' }
            $null = DockerExigir -Argumentos @('network', 'rm', $prefijo)
        }
        if ($imagenCreada) { $null = DockerExigir -Argumentos @('image', 'rm', $imagen) }
    }
    finally {
        foreach ($nombre in $variables.Keys) { [Environment]::SetEnvironmentVariable($nombre, $variables[$nombre], 'Process') }
        Stop-Transcript -ErrorAction SilentlyContinue | Out-Null
        Pop-Location
    }
}
