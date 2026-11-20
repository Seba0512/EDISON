[CmdletBinding(DefaultParameterSetName = 'Contenedor')]
param(
    [Parameter(ParameterSetName = 'Contenedor')]
    [ValidateNotNullOrEmpty()]
    [string]$Contenedor = 'edison-mysql',

    [Parameter(Mandatory = $true, ParameterSetName = 'Compose')]
    [switch]$Compose,

    [Parameter(ParameterSetName = 'Compose')]
    [string]$Proyecto,

    [Parameter(ParameterSetName = 'Compose')]
    [string]$ArchivoEntorno
)

$ErrorActionPreference = 'Stop'
$raiz = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$archivo = Join-Path $PSScriptRoot 'datos-de-prueba.sql'

# La clave se toma dentro del contenedor; no se imprime ni se incorpora a los argumentos del host.
# Se entra como root porque el script escribe en las bases edison y pagos.
$clienteMysql = 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql --default-character-set=utf8mb4 --user=root'
if ($PSCmdlet.ParameterSetName -eq 'Compose') {
    $base = @('compose', '--project-directory', $raiz, '--file', (Join-Path $raiz 'docker-compose.yml'))
    if ($Proyecto) { $base += @('--project-name', $Proyecto) }
    if ($ArchivoEntorno) {
        $base += @('--env-file', (Resolve-Path -LiteralPath $ArchivoEntorno).Path)
    }
    $argumentos = $base + @('exec', '-T', 'mysql', 'sh', '-c', $clienteMysql)
    $reinicio = 'docker compose restart servidor'
}
else {
    $argumentos = @('exec', '-i', $Contenedor, 'sh', '-c', $clienteMysql)
    $reinicio = 'cerrar el servidor con "salir" y volver a iniciarlo'
}

# En Windows PowerShell el valor predeterminado puede ser ASCII: preservar tildes y Unicode.
$codificacionAnterior = $OutputEncoding
try {
    $OutputEncoding = [Text.UTF8Encoding]::new($false)
    Write-Output 'Cargando db/datos-de-prueba.sql...'
    $sql = [IO.File]::ReadAllText($archivo, [Text.Encoding]::UTF8)
    $sql | & docker @argumentos
    if ($LASTEXITCODE -ne 0) {
        throw 'No se cargaron los datos de prueba (la transaccion se revirtio). Un error "Duplicate entry" indica que ya estaban cargados o que la base tiene datos propios: para empezar de cero, docker compose down -v y volver a levantar. Un error de tabla o base inexistente indica un volumen creado con un esquema anterior.'
    }
    Write-Output 'Datos de prueba cargados: usuarios juan, ana y sofia (clave clave123).'
    Write-Output "Falta reiniciar el servidor principal para programar la reserva pendiente y generar los comprobantes: $reinicio"
}
finally {
    $OutputEncoding = $codificacionAnterior
}
