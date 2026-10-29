# Se carga desde Probar-Docker.ps1 -Recuperacion. Reutiliza exclusivamente sus recursos descartables.
function SqlRecuperacion([string]$Consulta) {
    $resultado = DockerExigir -Argumentos @('exec', '-e', 'MYSQL_PWD=h04_solo_pruebas', $mysql,
        'mysql', '-u', 'root', '--batch', '--raw', '--skip-column-names', 'edison', '-e', $Consulta)
    return ($resultado -join "`n").Trim()
}
function ExigirRecuperacion([bool]$Condicion, [string]$Mensaje) {
    if (-not $Condicion) { throw "Recuperación: $Mensaje" }
}
function MarcaRecuperacion { return (Join-Path $script:recibosRecuperacion '.servidor-en-ejecucion') }
function FilasRecuperacion {
    return SqlRecuperacion 'SELECT (SELECT COUNT(*) FROM usuarios), (SELECT COUNT(*) FROM modelos), (SELECT COUNT(*) FROM reservas), (SELECT COUNT(*) FROM actividades), (SELECT COUNT(*) FROM secuencias_comprobantes);'
}
function ArchivosRecuperacion {
    return (@(Get-ChildItem -LiteralPath $script:imagenesRecuperacion, $script:recibosRecuperacion -Recurse -File |
        Where-Object Name -ne '.servidor-en-ejecucion' | Sort-Object FullName |
        ForEach-Object { $_.FullName + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join "`n")
}
function NuevoCasoRecuperacion([string]$Nombre) {
    ExigirRecuperacion (-not $script:servidorCreado) 'Un caso anterior dejó un servidor creado'
    $null = SqlRecuperacion 'DELETE FROM actividades; DELETE FROM secuencias_comprobantes; DELETE FROM reservas; DELETE FROM modelos; DELETE FROM usuarios;'
    $script:casoRecuperacion = Join-Path $datos $Nombre
    $script:imagenesRecuperacion = Join-Path $script:casoRecuperacion 'imagenes'
    $script:recibosRecuperacion = Join-Path $script:casoRecuperacion 'comprobantes'
    $null = New-Item -ItemType Directory -Path $script:imagenesRecuperacion, $script:recibosRecuperacion
}
function ArrancarRecuperacion([string]$Politica = 'true', [string]$SoloLectura = '', [switch]$Original,
    [switch]$Consola, [string]$Cadena = 'Server=mysql;Database=edison;User=root;Password=h04_solo_pruebas;DefaultCommandTimeout=25',
    [string]$Direccion = '0.0.0.0') {
    $opciones = @('run', '-d', '--name', $servidor, '--label', "prueba=$prefijo", '--network', $prefijo,
        '-p', '127.0.0.1::8080', '-e', "MYSQL_CADENA_CONEXION=$Cadena", '-e', 'PLAZO_RESERVA_SEGUNDOS=2',
        '-e', "BORRAR_DATOS_TRAS_CIERRE_INSEGURO=$Politica", '-e', "SERVIDOR_IP_ESCUCHA=$Direccion",
        '--mount', ('type=bind,source=' + $script:imagenesRecuperacion + ',target=/app/imagenes' + $(if ($SoloLectura -eq 'imagenes') { ',readonly' })),
        '--mount', ('type=bind,source=' + $script:recibosRecuperacion + ',target=/app/comprobantes' + $(if ($SoloLectura -eq 'comprobantes') { ',readonly' })))
    if ($Consola) {
        # script proporciona una PTY real a .NET. El FIFO permite enviar la orden desde Docker
        # sin exigir que la terminal del proceso que ejecuta la suite sea interactiva.
        $opciones += @('--entrypoint', 'sh', $imagen, '-c',
            'mkfifo /tmp/recuperacion-consola; exec 3<>/tmp/recuperacion-consola; exec script -q -e -c "dotnet /app/Servidor.dll" /dev/null <&3')
    }
    elseif ($Original) {
        $opciones += @('--entrypoint', 'dotnet', '--mount', "type=bind,source=$ServidorReferencia,target=/original,readonly", $imagen, '/original/Servidor.dll')
    } else { $opciones += $imagen }
    $null = DockerExigir -Argumentos $opciones
    $script:servidorCreado = $true
}
function PuertoRecuperacion { return [int](((DockerExigir -Argumentos @('port', $servidor, '8080')) -split ':')[-1].Trim()) }
function ClienteRecuperacion([string]$Modo) {
    DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), "--recuperacion-$Modo", (PuertoRecuperacion).ToString())
}
function ListoRecuperacion {
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    do {
        $logs = (DockerExigir -Argumentos @('logs', $servidor)) -join "`n"
        if ($logs.Contains('Servidor escuchando')) { ClienteRecuperacion 'listo'; return }
        $estado = DockerExigir -Argumentos @('inspect', '--format', '{{.State.Running}}', $servidor)
        ExigirRecuperacion ($estado -eq 'true') "Servidor terminó antes de escuchar: $logs"
        Start-Sleep -Milliseconds 100
    } while ($reloj.Elapsed.TotalSeconds -lt 40)
    throw 'Recuperación: Timeout esperando el listener'
}
function EsperarFinRecuperacion([int]$Codigo) {
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    while ((DockerExigir -Argumentos @('inspect', '--format', '{{.State.Running}}', $servidor)) -eq 'true') {
        if ($reloj.Elapsed.TotalSeconds -gt 40) { throw 'Recuperación: El servidor no terminó' }
        Start-Sleep -Milliseconds 100
    }
    $real = DockerExigir -Argumentos @('inspect', '--format', '{{.State.ExitCode}}', $servidor)
    ExigirRecuperacion ([int]$real -eq $Codigo) "ExitCode=$real, esperado=$Codigo"
    $script:ultimoLogRecuperacion = (DockerExigir -Argumentos @('logs', $servidor)) -join "`n"
    $script:ultimoLogRecuperacion | Set-Content -LiteralPath (Join-Path $script:casoRecuperacion ('servidor-' + [Guid]::NewGuid().ToString('N') + '.log'))
}
function QuitarRecuperacion {
    QuitarPropio -Nombre $servidor
    $script:servidorCreado = $false
}
function DetenerRecuperacion([string]$Senal = 'SIGTERM') {
    if ($Senal -eq 'stop') { $null = DockerExigir -Argumentos @('stop', '-t', '20', $servidor) }
    elseif ($Senal -eq 'salir') { $null = DockerExigir -Argumentos @('exec', $servidor, 'sh', '-c', 'printf "salir\n" > /tmp/recuperacion-consola') }
    else { $null = DockerExigir -Argumentos @('kill', '--signal', $Senal, $servidor) }
    EsperarFinRecuperacion 0
    ExigirRecuperacion (-not (Test-Path -LiteralPath (MarcaRecuperacion))) 'El cierre ordenado debe retirar la marca'
    QuitarRecuperacion
}
function ForzarRecuperacion {
    $null = DockerExigir -Argumentos @('kill', $servidor)
    EsperarFinRecuperacion 137
    ExigirRecuperacion (Test-Path -LiteralPath (MarcaRecuperacion) -PathType Leaf) 'SIGKILL debe dejar la marca'
    QuitarRecuperacion
}
function SembrarRecuperacion {
    ArrancarRecuperacion
    ListoRecuperacion
    ClienteRecuperacion 'crear'
    ExigirRecuperacion ((FilasRecuperacion) -match '^1\s+1\s+2\s+\d+\s+1$') 'El dataset debe incluir las cinco tablas'
    ExigirRecuperacion (@(Get-ChildItem -LiteralPath $script:imagenesRecuperacion -File).Count -eq 1) 'SR3 debe quitar la imagen del modelo dado de baja'
}
function CerrarConClientesRecuperacion {
    $listos = Join-Path $script:casoRecuperacion 'clientes-listos'
    $salida = Join-Path $script:casoRecuperacion 'clientes.log'
    $errores = Join-Path $script:casoRecuperacion 'clientes-error.log'
    $prueba = Join-Path $publicado 'Servidor.Tests.dll'
    $proceso = Start-Process -FilePath (Get-Command dotnet).Source -WindowStyle Hidden -PassThru `
        -ArgumentList @(('"' + $prueba + '"'), '--recuperacion-clientes', (PuertoRecuperacion), ('"' + $listos + '"')) `
        -RedirectStandardOutput $salida -RedirectStandardError $errores
    try {
        $reloj = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath $listos) -and -not $proceso.HasExited -and $reloj.Elapsed.TotalSeconds -lt 15) {
            Start-Sleep -Milliseconds 100
        }
        ExigirRecuperacion (Test-Path -LiteralPath $listos) 'Los clientes deben estar conectados antes del cierre'
        DetenerRecuperacion 'stop'
        while (-not $proceso.HasExited -and $reloj.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 100 }
        ExigirRecuperacion ($proceso.HasExited -and $proceso.ExitCode -eq 0) 'Los clientes deben recibir EOF y finalizar'
        Get-Content -LiteralPath $salida
    } finally {
        if (-not $proceso.HasExited) { Stop-Process -Id $proceso.Id -Force }
        $proceso.Dispose()
    }
}
function ProbarSqlRecuperacion([switch]$Original) {
    NuevoCasoRecuperacion $(if ($Original) { 'fallo-sql-original' } else { 'fallo-sql' })
    SembrarRecuperacion
    ForzarRecuperacion
    $antes = FilasRecuperacion
    $archivos = ArchivosRecuperacion
    $null = SqlRecuperacion "CREATE TRIGGER recuperacion_impide_borrar BEFORE DELETE ON usuarios FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Recuperacion SQL inyectado';"
    try {
        ArrancarRecuperacion -Original:$Original
        EsperarFinRecuperacion 1
        ExigirRecuperacion ((FilasRecuperacion) -eq $antes) 'El rollback debe conservar todas las filas, no solo usuarios'
        ExigirRecuperacion ((ArchivosRecuperacion) -eq $archivos) 'Un fallo SQL no debe comenzar el borrado físico'
        ExigirRecuperacion (-not $script:ultimoLogRecuperacion.Contains('Limpieza tras cierre inseguro completada')) 'No debe anunciar recuperación exitosa'
        $existe = Test-Path -LiteralPath (MarcaRecuperacion) -PathType Leaf
        ExigirRecuperacion ($existe -ne [bool]$Original) 'La versión corregida debe conservar la marca; la original reproduce su pérdida'
        Write-Output $(if ($Original) { 'DEFECTO REPRODUCIDO | fallo de limpieza SQL original pierde marca tras rollback' } else { 'PASS | Limpieza SQL rollback completo y marca pendiente conservada' })
    } finally { $null = SqlRecuperacion 'DROP TRIGGER recuperacion_impide_borrar;' }
    QuitarRecuperacion
    ArrancarRecuperacion -Original:$Original
    ListoRecuperacion
    if ($Original) {
        ExigirRecuperacion ((FilasRecuperacion) -match '^1\s+1\s+2\s+') 'La original debe reproducir la omisión del reintento'
        ClienteRecuperacion 'verificar'
        Write-Output 'DEFECTO REPRODUCIDO | fallo de limpieza SQL original omite limpieza en segundo arranque'
    } else {
        ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0" -and (ArchivosRecuperacion) -eq '') 'El segundo arranque debe vaciar SQL y archivos'
        Write-Output 'PASS | Limpieza SQL segundo arranque reintenta y completa SQL y filesystem'
    }
    DetenerRecuperacion 'stop'
}
function ProbarRecuperacion {
    ExigirRecuperacion ((DockerExigir -Argumentos @('inspect', '--format', '{{index .Config.Labels "prueba"}}', $mysql)) -eq $prefijo) 'La BD no pertenece a esta ejecución'
    if ($ServidorReferencia) {
        $script:ServidorReferencia = (Resolve-Path -LiteralPath $ServidorReferencia).Path
        ExigirRecuperacion (Test-Path -LiteralPath (Join-Path $ServidorReferencia 'Servidor.dll')) 'Falta el binario del release'
        ProbarSqlRecuperacion -Original
    }
    ProbarSqlRecuperacion

    # Cierre ordenado, recreación y contenido independiente en las cinco tablas y ambos directorios.
    NuevoCasoRecuperacion 'cierre-ordenado-y-funciones'
    SembrarRecuperacion
    DotnetExigir -Argumentos @((Join-Path $publicado 'Servidor.Tests.dll'), '--recuperacion-cliente-real', (PuertoRecuperacion).ToString(),
        (Join-Path $raiz 'Cliente/bin/Release/net8.0/Cliente.dll'))
    $archivos = ArchivosRecuperacion
    CerrarConClientesRecuperacion
    $antes = FilasRecuperacion
    ExigirRecuperacion ($antes -match '^1\s+1\s+2\s+\d+\s+1$' -and (ArchivosRecuperacion) -eq $archivos) 'docker stop debe conservar SQL y bytes'
    foreach ($senal in @('SIGTERM', 'SIGINT', 'salir')) {
        ArrancarRecuperacion -Consola:($senal -eq 'salir')
        ListoRecuperacion
        ExigirRecuperacion (-not (((DockerExigir -Argumentos @('logs', $servidor)) -join "`n").Contains('se descartan usuarios'))) 'Un cierre seguro no debe activar limpieza'
        DetenerRecuperacion $senal
        ExigirRecuperacion ((FilasRecuperacion) -eq $antes -and (ArchivosRecuperacion) -eq $archivos) 'Señal o consola debe conservar datos y archivos'
        Write-Output "PASS | Cierre ordenado $senal conserva SQL y SHA-256; retira marca"
    }
    # Recuperación de un TXT ausente sin duplicar Compra ni secuencia, con cierre anterior seguro.
    Get-ChildItem -LiteralPath $script:recibosRecuperacion -Recurse -Filter '*.txt' | Remove-Item
    ArrancarRecuperacion
    ListoRecuperacion
    ClienteRecuperacion 'verificar'
    ExigirRecuperacion ((ArchivosRecuperacion) -eq $archivos) 'El TXT regenerado debe coincidir byte a byte'
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Regresión funcional recuperación de TXT conserva SHA-256 y no duplica Compra'

    NuevoCasoRecuperacion 'cierre-forzado'
    SembrarRecuperacion
    ForzarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0" -and (ArchivosRecuperacion) -eq '') 'true debe vaciar las cinco tablas y ambos directorios'
    ExigirRecuperacion (Test-Path -LiteralPath (MarcaRecuperacion)) 'La ejecución actual debe tener su marca hasta cerrar'
    DetenerRecuperacion 'stop'
    ArrancarRecuperacion
    ListoRecuperacion
    ExigirRecuperacion (-not (((DockerExigir -Argumentos @('logs', $servidor)) -join "`n").Contains('se descartan usuarios'))) 'No debe quedar una falsa recuperación pendiente'
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Cierre forzado SIGKILL true limpia; siguiente cierre y arranque no repiten recuperación'

    foreach ($carpeta in @('imagenes', 'comprobantes')) {
        NuevoCasoRecuperacion ('fallo-disco-' + $carpeta)
        SembrarRecuperacion
        ForzarRecuperacion
        ArrancarRecuperacion -SoloLectura $carpeta
        EsperarFinRecuperacion 1
        ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0") 'SQL ya confirmó antes del fallo físico'
        ExigirRecuperacion ((Test-Path -LiteralPath (MarcaRecuperacion)) -and (ArchivosRecuperacion) -ne '') 'El fallo físico debe conservar residuos y marca'
        ExigirRecuperacion ($script:ultimoLogRecuperacion.Contains('Limpieza incompleta') -and -not $script:ultimoLogRecuperacion.Contains('Servidor escuchando')) 'No debe aceptar clientes con limpieza incompleta'
        QuitarRecuperacion
        ArrancarRecuperacion
        ListoRecuperacion
        ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0" -and (ArchivosRecuperacion) -eq '') 'Remontar con escritura debe permitir reintento automático'
        DetenerRecuperacion 'stop'
        Write-Output "PASS | Limpieza de archivos $carpeta read-only tras commit conserva marca y reintenta sin reconstruirla"
    }

    NuevoCasoRecuperacion 'borrado-desactivado'
    SembrarRecuperacion
    ForzarRecuperacion
    $antes = FilasRecuperacion
    $archivos = ArchivosRecuperacion
    ArrancarRecuperacion -Politica 'false'
    ListoRecuperacion
    ExigirRecuperacion ((FilasRecuperacion) -eq $antes -and (ArchivosRecuperacion) -eq $archivos) 'false debe conservar SQL y archivos tras SIGKILL'
    ClienteRecuperacion 'verificar'
    DetenerRecuperacion 'stop'
    ArrancarRecuperacion
    ListoRecuperacion
    ClienteRecuperacion 'verificar'
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Conservación de datos false conserva datos; un cierre seguro posterior permite volver a true sin borrado'

    ProbarArranqueRecuperacion
    Write-Output 'PASS | Recuperación aceptación completa con MySQL, TCP y filesystem independientes'
}

function ProbarArranqueRecuperacion {
    NuevoCasoRecuperacion 'arranque-mysql-agotado'
    ArrancarRecuperacion -Cadena 'Server=mysql;Port=1;Database=edison;User=root;Password=h04_solo_pruebas;ConnectionTimeout=1'
    EsperarFinRecuperacion 1
    ExigirRecuperacion (-not (Test-Path -LiteralPath (MarcaRecuperacion))) 'Agotar la espera MySQL no debe crear marca'
    QuitarRecuperacion
    # La espera inicial no crea marca ni borra una marca previa. SIGTERM cancela esa espera.
    foreach ($previa in @($false, $true)) {
        NuevoCasoRecuperacion ('arranque-mysql-' + $previa)
        if ($previa) { [IO.File]::WriteAllText((MarcaRecuperacion), 'recuperación previa sintética') }
        ArrancarRecuperacion -Cadena 'Server=mysql;Port=1;Database=edison;User=root;Password=h04_solo_pruebas;ConnectionTimeout=1'
        Start-Sleep -Milliseconds 700
        $null = DockerExigir -Argumentos @('kill', '--signal', 'SIGTERM', $servidor)
        EsperarFinRecuperacion 0
        ExigirRecuperacion ((Test-Path -LiteralPath (MarcaRecuperacion)) -eq $previa) 'Cancelar espera MySQL no debe crear ni retirar marca'
        QuitarRecuperacion
    }
    NuevoCasoRecuperacion 'arranque-marca'
    $null = New-Item -ItemType Directory -Path (MarcaRecuperacion)
    ArrancarRecuperacion
    EsperarFinRecuperacion 1
    ExigirRecuperacion (Test-Path -LiteralPath (MarcaRecuperacion) -PathType Container) 'No debe borrar la obstrucción ni aceptar clientes'
    QuitarRecuperacion
    # Archivo y directorio pertenecen a este caso descartable y se elimina únicamente la obstrucción vacía.
    Remove-Item -LiteralPath (MarcaRecuperacion)
    ArrancarRecuperacion
    ListoRecuperacion
    DetenerRecuperacion 'stop'

    NuevoCasoRecuperacion 'arranque-reponer-marca'
    [IO.File]::WriteAllText((MarcaRecuperacion), 'marca previa que debe sobrevivir a un error de escritura')
    ArrancarRecuperacion -SoloLectura 'comprobantes'
    EsperarFinRecuperacion 1
    ExigirRecuperacion ((Get-Content -LiteralPath (MarcaRecuperacion) -Raw) -eq 'marca previa que debe sobrevivir a un error de escritura') 'Fallar al escribir la marca previa no debe eliminarla ni truncarla'
    QuitarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    DetenerRecuperacion 'stop'

    NuevoCasoRecuperacion 'arranque-listener'
    ArrancarRecuperacion -Direccion '192.0.2.1'
    EsperarFinRecuperacion 1
    ExigirRecuperacion (Test-Path -LiteralPath (MarcaRecuperacion) -PathType Leaf) 'Fallo de bind posterior a crear marca debe conservarla'
    QuitarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Inicialización y cierre MySQL ausente, cancelación, fallo al crear marca y fallo de listener'

    NuevoCasoRecuperacion 'arranque-reconciliacion'
    # Disponibilidad solo consulta reservas/secuencias; quitar modelos falla después de crear la marca.
    $null = SqlRecuperacion 'RENAME TABLE modelos TO recuperacion_modelos_apartados;'
    try {
        ArrancarRecuperacion
        EsperarFinRecuperacion 1
        ExigirRecuperacion (Test-Path -LiteralPath (MarcaRecuperacion)) 'Error SQL de reconciliación debe conservar marca'
    } finally { $null = SqlRecuperacion 'RENAME TABLE recuperacion_modelos_apartados TO modelos;' }
    QuitarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Inicialización y cierre fallo de reconciliación conserva marca; restaurar tabla permite siguiente arranque'

    NuevoCasoRecuperacion 'arranque-cancelar-limpieza'
    SembrarRecuperacion
    ForzarRecuperacion
    $antes = FilasRecuperacion
    $null = SqlRecuperacion 'CREATE TRIGGER recuperacion_demora BEFORE DELETE ON usuarios FOR EACH ROW DO SLEEP(15);'
    try {
        ArrancarRecuperacion
        $reloj = [Diagnostics.Stopwatch]::StartNew()
        do {
            # Dentro del trigger MySQL puede mostrar DO SLEEP como INFO, en lugar del DELETE exterior.
            $enSql = SqlRecuperacion "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB='edison' AND STATE='User sleep' AND ID <> CONNECTION_ID();"
            if ($enSql -eq '1') { break }
            Start-Sleep -Milliseconds 100
        } while ($reloj.Elapsed.TotalSeconds -lt 15)
        ExigirRecuperacion ($enSql -eq '1') 'Debe alcanzar el DELETE demorado antes de enviar SIGTERM'
        $null = DockerExigir -Argumentos @('kill', '--signal', 'SIGTERM', $servidor)
        EsperarFinRecuperacion 0
        ExigirRecuperacion ((FilasRecuperacion) -eq $antes -and (Test-Path -LiteralPath (MarcaRecuperacion))) 'Cancelar SQL debe revertir y conservar recuperación pendiente'
    } finally { $null = SqlRecuperacion 'DROP TRIGGER recuperacion_demora;' }
    QuitarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0" -and (ArchivosRecuperacion) -eq '') 'El reintento tras cancelar debe completar limpieza'
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Inicialización y cierre SIGTERM durante DELETE revierte transacción y mantiene reintento'

    NuevoCasoRecuperacion 'arranque-drenaje'
    SembrarRecuperacion
    $null = SqlRecuperacion 'CREATE TRIGGER recuperacion_demora_cierre BEFORE UPDATE ON reservas FOR EACH ROW DO SLEEP(10);'
    try {
        ClienteRecuperacion 'reservar'
        $reloj = [Diagnostics.Stopwatch]::StartNew()
        do {
            $enSql = SqlRecuperacion "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB='edison' AND STATE='User sleep' AND ID <> CONNECTION_ID();"
            if ($enSql -eq '1') { break }
            Start-Sleep -Milliseconds 100
        } while ($reloj.Elapsed.TotalSeconds -lt 8)
        ExigirRecuperacion ($enSql -eq '1') 'Debe haber una resolución SQL en curso antes del cierre'
        $null = DockerExigir -Argumentos @('stop', '-t', '20', $servidor)
        EsperarFinRecuperacion 1
        ExigirRecuperacion ((Test-Path -LiteralPath (MarcaRecuperacion)) -and $script:ultimoLogRecuperacion.Contains('cierre quedó incompleto')) 'El timeout de drenaje debe conservar marca y devolver error'
    } finally { $null = SqlRecuperacion 'DROP TRIGGER recuperacion_demora_cierre;' }
    QuitarRecuperacion
    ArrancarRecuperacion
    ListoRecuperacion
    ExigirRecuperacion ((FilasRecuperacion) -eq "0`t0`t0`t0`t0" -and (ArchivosRecuperacion) -eq '') 'Tras drenaje incompleto debe aplicar la política en el siguiente arranque'
    DetenerRecuperacion 'stop'
    Write-Output 'PASS | Inicialización y cierre timeout de drenaje real no retira marca ni informa cierre exitoso'
}
