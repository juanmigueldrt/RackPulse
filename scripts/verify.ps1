<#
.SYNOPSIS
  Verificación canónica de RackPulse: compila la solución y ejecuta los tests.

.DESCRIPTION
  No publica, no toca la base de datos real del usuario ni aplica migraciones sobre ella.
  Los tests usan SQLite en memoria o archivos temporales.

  Si la máquina no tiene el runtime de .NET 8 (los proyectos apuntan a net8.0), el host de tests
  no arranca. En ese caso el script activa DOTNET_ROLL_FORWARD=Major solo para este proceso.

.PARAMETER SkipTests
  Solo compila.

.PARAMETER Filter
  Filtro de `dotnet test --filter` para ejecutar un subconjunto.

.EXAMPLE
  pwsh scripts/verify.ps1
  pwsh scripts/verify.ps1 -Filter "FullyQualifiedName~Traceability"
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [string]$Filter
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'RackPulse.sln'

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    & $Action
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FALLO: $Name (código $LASTEXITCODE)" -ForegroundColor Red
        exit $LASTEXITCODE
    }
    Write-Host ("OK: {0} ({1:n0} s)" -f $Name, $watch.Elapsed.TotalSeconds) -ForegroundColor Green
}

Invoke-Step 'Compilación (dotnet build)' {
    # Sin -warnaserror: la app tiene avisos heredados (MVVMTK0045, CS0618) medidos en docs/quality.md.
    dotnet build $solution --nologo -v quiet
}

if (-not $SkipTests) {
    $runtimes = dotnet --list-runtimes
    $hasNet8 = [bool]($runtimes | Select-String -Pattern '^Microsoft\.NETCore\.App 8\.')
    if (-not $hasNet8 -and -not $env:DOTNET_ROLL_FORWARD) {
        Write-Host 'Runtime de .NET 8 no instalado: DOTNET_ROLL_FORWARD=Major para este proceso.' -ForegroundColor Yellow
        $env:DOTNET_ROLL_FORWARD = 'Major'
    }

    $testArgs = @('test', $solution, '--no-build', '--nologo')
    if ($Filter) { $testArgs += @('--filter', $Filter) }

    Invoke-Step 'Tests (dotnet test)' {
        dotnet @testArgs | Tee-Object -Variable testOutput
        # Un filtro sin coincidencias termina con código 0: se trata como fallo.
        if ($LASTEXITCODE -eq 0 -and -not ($testOutput -match 'Total:\s+[1-9]')) {
            Write-Host 'Ningún test ejecutado: revisa el filtro.' -ForegroundColor Red
            $global:LASTEXITCODE = 1
        }
    }
}

Write-Host 'Verificación completa.' -ForegroundColor Green
