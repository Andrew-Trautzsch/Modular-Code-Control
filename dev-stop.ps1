<#
.SYNOPSIS
    Stops the local MCC dev environment started by dev-start.ps1.

.DESCRIPTION
    Stops the dashboard API and the PostgreSQL container. The database's data is kept (in a Docker
    volume) unless you pass -DeleteData. Also clears MCC_API_URL and MCC_API_TOKEN from this session if
    dev-start.ps1 set them, so `mcc run` stops trying to upload.

.PARAMETER DeleteData
    Also delete the database volume (all stored runs and findings). Asks for confirmation.
#>
[CmdletBinding()]
param(
    [switch]$DeleteData
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# Runs a native command (docker, dotnet) and shows its output. Windows PowerShell 5.1 turns anything a native
# program writes to stderr (docker's progress lines, for example) into errors when output is redirected, which
# would stop this script under ErrorActionPreference=Stop. Success is judged by the exit code instead.
function Invoke-Native([scriptblock]$Command) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Command 2>&1 | ForEach-Object { Write-Host "$_" }
        return $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
}

$pidFile = Join-Path $root '.dev/api.pid'

# 1. API: by saved process ID, then (fallback) whatever Mcc.Api process holds the port.
$stopped = $false
if (Test-Path $pidFile) {
    $process = Get-Process -Id ([int](Get-Content $pidFile)) -ErrorAction SilentlyContinue
    if ($process -and $process.ProcessName -eq 'Mcc.Api') {
        Stop-Process -Id $process.Id -Force
        $stopped = $true
    }
    Remove-Item $pidFile -Force
}

Get-Process -Name 'Mcc.Api' -ErrorAction SilentlyContinue | ForEach-Object {
    Stop-Process -Id $_.Id -Force
    $stopped = $true
}

if ($stopped) {
    Write-Host 'API stopped.' -ForegroundColor Green
} else {
    Write-Host 'API was not running.'
}

# 2. Database
if ($DeleteData) {
    $answer = Read-Host 'Delete all data in the local MCC database? Type yes to confirm'
    if ($answer -ne 'yes') {
        Write-Host 'Keeping the data.'
        $DeleteData = $false
    }
}

Push-Location $root
try {
    if ($DeleteData) {
        Invoke-Native { docker compose down -v } | Out-Null
        Write-Host 'PostgreSQL stopped and its data deleted.' -ForegroundColor Yellow
    } else {
        Invoke-Native { docker compose down } | Out-Null
        Write-Host 'PostgreSQL stopped (data kept; .\dev-stop.ps1 -DeleteData removes it).' -ForegroundColor Green
    }
} finally {
    Pop-Location
}

# 3. Session variables set by dev-start.ps1
if ($env:MCC_API_TOKEN -eq 'mcc-dev-token') {
    Remove-Item Env:MCC_API_URL, Env:MCC_API_TOKEN -ErrorAction SilentlyContinue
    Write-Host 'Cleared MCC_API_URL and MCC_API_TOKEN from this session.'
}
