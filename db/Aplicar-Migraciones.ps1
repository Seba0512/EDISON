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
$carpeta = Join-Path $PSScriptRoot 'migrations'
$archivos = @(Get-ChildItem -LiteralPath $carpeta -Filter '*.sql' -File)
if ($archivos.Count -eq 0) { throw 'No se encontraron migraciones SQL en db/migrations.' }

$migraciones = foreach ($archivo in $archivos) {
    if ($archivo.Name -notmatch '^(\d+)_.+\.sql$') {
        throw "Nombre de migracion invalido: $($archivo.Name). Usar un prefijo numerico seguido de guion bajo."
    }
    [PSCustomObject]@{ Numero = [long]$Matches[1]; Archivo = $archivo }
}
if (@($migraciones | Group-Object Numero | Where-Object Count -gt 1).Count -gt 0) {
    throw 'Hay migraciones con el mismo prefijo numerico. Corregirlas antes de continuar.'
}
$migraciones = @($migraciones | Sort-Object Numero)

# La clave se toma dentro del contenedor; no se imprime ni se incorpora a los argumentos del host.
$clienteMysql = 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql --default-character-set=utf8mb4 --user=root --database=edison'
if ($PSCmdlet.ParameterSetName -eq 'Compose') {
    $argumentos = @('compose', '--project-directory', $raiz, '--file', (Join-Path $raiz 'docker-compose.yml'))
    if ($Proyecto) { $argumentos += @('--project-name', $Proyecto) }
    if ($ArchivoEntorno) {
        $argumentos += @('--env-file', (Resolve-Path -LiteralPath $ArchivoEntorno).Path)
    }
    $argumentos += @('exec', '-T', 'mysql', 'sh', '-c', $clienteMysql)
}
else {
    $argumentos = @('exec', '-i', $Contenedor, 'sh', '-c', $clienteMysql)
}

# En Windows PowerShell el valor predeterminado puede ser ASCII: preservar tildes y Unicode.
$codificacionAnterior = $OutputEncoding
try {
    $OutputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($migracion in $migraciones) {
        Write-Output "Aplicando $($migracion.Archivo.Name)..."
        $sql = [IO.File]::ReadAllText($migracion.Archivo.FullName, [Text.Encoding]::UTF8)
        $sql | & docker @argumentos
        if ($LASTEXITCODE -ne 0) {
            throw "Fallo $($migracion.Archivo.Name). No se ejecutaron las migraciones siguientes. Revisar el error y repetir el comando despues de corregirlo."
        }
    }
    Write-Output "Migraciones completadas: $($migraciones.Count)."
}
finally {
    $OutputEncoding = $codificacionAnterior
}
