<#
.SYNOPSIS
    Starts the local MCC dev environment: PostgreSQL (Docker), the dashboard API, and the dashboard.

.DESCRIPTION
    1. Starts PostgreSQL with docker compose and waits until it is healthy.
    2. Builds the API and starts it in the background on http://localhost:5191 (logs in .dev/).
    3. Waits for GET /health.
    4. Starts the dashboard's dev server on http://localhost:5173 (installing its packages the first
       time). It forwards API requests with the dev token, so the browser never holds it.
    5. Sets MCC_API_URL and MCC_API_TOKEN in this PowerShell session so `mcc run` uploads telemetry
       automatically.

    Run it from the repo root as .\dev-start.ps1 (not with `powershell -File`), so the environment
    variables stay in your session. The API and dashboard run detached from the terminal: it stays usable, and
    closing it doesn't stop them. Stop everything with .\dev-stop.ps1 (from any window).

.PARAMETER Port
    Port for the API. Defaults to 5191.

.PARAMETER NoDashboard
    Start only the database and the API.
#>
[CmdletBinding()]
param(
    [int]$Port = 5191,
    [switch]$NoDashboard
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


# Starts a server in the background, detached from this terminal: it gets its own hidden console, so it can't read
# what you type here (Vite would otherwise listen for its keyboard shortcuts and swallow keystrokes) and isn't
# stopped by Ctrl+C or by closing this window. Its input is empty and its output goes to the log files. Returns the
# server's own process (not the cmd.exe that launched it), so the saved process ID is the server.
function Start-Server([string]$FilePath, [string]$Arguments, [string]$WorkingDirectory, [string]$OutLog, [string]$ErrLog) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $env:ComSpec
    # cmd /c ""program" args < NUL > "out" 2> "err"": cmd removes the outer quotes and keeps the inner ones.
    $info.Arguments = '/d /c ""{0}" {1} < NUL > "{2}" 2> "{3}""' -f $FilePath, $Arguments, $OutLog, $ErrLog
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $shell = [System.Diagnostics.Process]::Start($info)

    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline -and -not $shell.HasExited) {
        $child = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($shell.Id) AND Name <> 'conhost.exe'" -ErrorAction SilentlyContinue
        if ($child) {
            return Get-Process -Id @($child)[0].ProcessId
        }
        Start-Sleep -Milliseconds 100
    }
    return $shell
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
        $process = Start-Server -FilePath $exe -Arguments '' -WorkingDirectory (Join-Path $root 'src/Mcc.Api') -OutLog $outLog -ErrLog $errLog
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

# 4. Dashboard
$dashboardUrl = 'http://localhost:5173'
$dashboardDir = Join-Path $root 'web/dashboard'
$dashboardPidFile = Join-Path $devDir 'dashboard.pid'

function Test-Dashboard {
    try {
        return (Invoke-WebRequest -Uri $dashboardUrl -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200
    } catch {
        return $false
    }
}

if (-not $NoDashboard) {
    if ((Test-Path $dashboardPidFile) -and (Get-Process -Id ([int](Get-Content $dashboardPidFile)) -ErrorAction SilentlyContinue) -and (Test-Dashboard)) {
        Write-Host "Dashboard is already running at $dashboardUrl." -ForegroundColor Green
    } else {
        $node = Get-Command node -ErrorAction SilentlyContinue
        if (-not $node) {
            throw 'Node.js is not installed (the dashboard needs Node 20.19 or later). Install it, or pass -NoDashboard.'
        }

        if (-not (Test-Path (Join-Path $dashboardDir 'node_modules'))) {
            Write-Step 'Installing dashboard packages (first run only)'
            Push-Location $dashboardDir
            try {
                if ((Invoke-Native { npm ci --no-audit --no-fund }) -ne 0) { throw 'npm ci failed (see output above).' }
            } finally {
                Pop-Location
            }
        }

        Write-Step "Starting the dashboard on $dashboardUrl"
        $dashboardOut = Join-Path $devDir 'dashboard.log'
        $dashboardErr = Join-Path $devDir 'dashboard.err.log'
        $vite = Join-Path $dashboardDir 'node_modules/vite/bin/vite.js'
        # The dev server's proxy sends API requests to $apiUrl with this token. Node is started directly (not
        # through npm) so the saved process ID is the server itself.
        $env:MCC_API_URL = $apiUrl
        $env:MCC_API_TOKEN = $token
        $dashboard = Start-Server -FilePath $node.Source -Arguments "`"$vite`"" -WorkingDirectory $dashboardDir -OutLog $dashboardOut -ErrLog $dashboardErr
        Set-Content -Path $dashboardPidFile -Value $dashboard.Id

        $deadline = (Get-Date).AddSeconds(60)
        while (-not (Test-Dashboard)) {
            if ($dashboard.HasExited) {
                throw "The dashboard stopped during startup. See $dashboardOut and $dashboardErr."
            }
            if ((Get-Date) -gt $deadline) {
                throw "The dashboard did not start within 60 seconds. See $dashboardOut."
            }
            Start-Sleep -Milliseconds 500
        }
    }
}

$env:MCC_API_URL = $apiUrl
$env:MCC_API_TOKEN = $token

Write-Host ''
Write-Host 'MCC dev environment is running.' -ForegroundColor Green
if (-not $NoDashboard) {
    Write-Host "  Dashboard:  $dashboardUrl" -ForegroundColor Green
}
Write-Host "  API:        $apiUrl  (health: $apiUrl/health, OpenAPI: $apiUrl/openapi/v1.json)"
Write-Host "  Token:      $token"
Write-Host '  Database:   PostgreSQL on localhost:5432 (db/user mcc, password mcc_dev)'
Write-Host "  Logs:       $devDir"
Write-Host '  This session now has MCC_API_URL and MCC_API_TOKEN set, so `mcc run` uploads telemetry.'
Write-Host '  Stop with:  .\dev-stop.ps1'
