<#
.SYNOPSIS
    Starts the local MCC dev environment: PostgreSQL (Docker) and the dashboard API.

.DESCRIPTION
    1. Starts PostgreSQL with docker compose and waits until it is healthy.
    2. Builds the API and starts it in the background on http://localhost:5191 (logs in .dev/).
    3. Waits for GET /health, then sets MCC_API_URL and MCC_API_TOKEN in this PowerShell session so
       `mcc run` uploads telemetry automatically.

    Run it from the repo root as .\dev-start.ps1 (not with `powershell -File`), so the environment
    variables stay in your session. Stop everything with .\dev-stop.ps1.

.PARAMETER Port
    Port for the API. Defaults to 5191.
#>
[CmdletBinding()]
param(
    [int]$Port = 5191
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$devDir = Join-Path $root '.dev'
$pidFile = Join-Path $devDir 'api.pid'
$apiUrl = "http://localhost:$Port"
$token = 'mcc-dev-token'   # matches src/Mcc.Api/appsettings.Development.json

function Write-Step([string]$message) { Write-Host "==> $message" -ForegroundColor Cyan }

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


function Test-Health {
    try {
        $health = Invoke-RestMethod -Uri "$apiUrl/health" -TimeoutSec 2
        return $health.status -eq 'healthy'
    } catch {
        return $false
    }
}

New-Item -ItemType Directory -Force -Path $devDir | Out-Null

# Already running?
if ((Test-Path $pidFile) -and (Get-Process -Id ([int](Get-Content $pidFile)) -ErrorAction SilentlyContinue) -and (Test-Health)) {
    Write-Host "MCC API is already running at $apiUrl." -ForegroundColor Green
} else {
    # 1. Database
    Write-Step 'Checking Docker'
    if ((Invoke-Native { docker info --format '{{.ServerVersion}}' }) -ne 0) {
        throw 'Docker is not running. Start Docker Desktop and try again.'
    }

    Write-Step 'Starting PostgreSQL (docker compose)'
    Push-Location $root
    try {
        if ((Invoke-Native { docker compose up -d --wait }) -ne 0) { throw 'docker compose up failed (see output above).' }
    } finally {
        Pop-Location
    }

    # 2. API
    Write-Step 'Building the API'
    $project = Join-Path $root 'src/Mcc.Api'
    if ((Invoke-Native { dotnet build $project -nologo -v q }) -ne 0) { throw 'Build failed (see output above).' }

    $exe = Join-Path $root 'src/Mcc.Api/bin/Debug/net10.0/Mcc.Api.exe'
    $outLog = Join-Path $devDir 'api.log'
    $errLog = Join-Path $devDir 'api.err.log'

    Write-Step "Starting the API on $apiUrl"
    # Run the built program directly (not `dotnet run`) so the saved process ID is the API itself.
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:ASPNETCORE_URLS = $apiUrl
    try {
        $process = Start-Process -FilePath $exe -WorkingDirectory (Join-Path $root 'src/Mcc.Api') `
            -RedirectStandardOutput $outLog -RedirectStandardError $errLog -WindowStyle Hidden -PassThru
    } finally {
        Remove-Item Env:ASPNETCORE_ENVIRONMENT, Env:ASPNETCORE_URLS -ErrorAction SilentlyContinue
    }
    Set-Content -Path $pidFile -Value $process.Id

    # 3. Wait until it answers
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Health)) {
        if ($process.HasExited) {
            throw "The API stopped during startup. See $outLog and $errLog."
        }
        if ((Get-Date) -gt $deadline) {
            throw "The API did not become healthy within 60 seconds. See $outLog."
        }
        Start-Sleep -Milliseconds 500
    }
}

$env:MCC_API_URL = $apiUrl
$env:MCC_API_TOKEN = $token

Write-Host ''
Write-Host 'MCC dev environment is running.' -ForegroundColor Green
Write-Host "  API:        $apiUrl  (health: $apiUrl/health, OpenAPI: $apiUrl/openapi/v1.json)"
Write-Host "  Token:      $token"
Write-Host '  Database:   PostgreSQL on localhost:5432 (db/user mcc, password mcc_dev)'
Write-Host "  Logs:       $devDir"
Write-Host '  This session now has MCC_API_URL and MCC_API_TOKEN set, so `mcc run` uploads telemetry.'
Write-Host '  Stop with:  .\dev-stop.ps1'
