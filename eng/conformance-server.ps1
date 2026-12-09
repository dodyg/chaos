# Runs the black-box API conformance suite (CLOUDFLARE.md, CF2) against Chaos.Server.
#
# Starts a disposable PostgreSQL and a Mailpit through wslc (no Docker, see AGENTS.md), migrates the database, starts
# Chaos.Server in Development, runs tests/Chaos.Api.Conformance and stops everything it started.
#
#   pwsh eng/conformance-server.ps1                 # start, run, stop
#   pwsh eng/conformance-server.ps1 -KeepRunning    # leave the stack up and print how to run the suite by hand
#   pwsh eng/conformance-server.ps1 -Filter "/*/*/WebReadTests/*"   # a TUnit tree-node filter
#
# The PostgreSQL container is test-only: durability is off (AGENTS.md, "Server test PostgreSQL speed").
param(
    [switch]$KeepRunning,
    [string]$Filter,
    [int]$PgPort = 55433,
    [int]$SmtpPort = 51025,
    [int]$MailHttpPort = 58025,
    [int]$ServerPort = 5080
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$pg = "chaos-conf-pg"
$mail = "chaos-conf-mailpit"
$password = "conformance-only"
$server = $null

function Stop-Stack {
    if ($script:server -and -not $script:server.HasExited) {
        Stop-Process -Id $script:server.Id -Force -ErrorAction SilentlyContinue
    }
    wslc rm -f $pg 2>$null | Out-Null
    wslc rm -f $mail 2>$null | Out-Null
}

try {
    Stop-Stack
    Write-Host "Starting PostgreSQL and Mailpit..."
    wslc run -d --name $pg -e POSTGRES_PASSWORD=$password -p "${PgPort}:5432" postgres:18.7 -c fsync=off -c synchronous_commit=off -c full_page_writes=off -c max_connections=200 | Out-Null
    wslc run -d --name $mail -p "${SmtpPort}:1025" -p "${MailHttpPort}:8025" axllent/mailpit:v1.34.0 | Out-Null

    $connection = "Host=127.0.0.1;Port=$PgPort;Username=postgres;Password=$password;Database=chaos"
    # PostgreSQL needs a few seconds before it accepts connections; the migrator retries until it does.
    $env:ConnectionStrings__chaos = $connection
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $env:Smtp__Host = "127.0.0.1"
    $env:Smtp__Port = "$SmtpPort"
    # The suite signs in from one address many times; the production limits (20 form posts per IP per hour) would refuse it.
    $env:SignIn__MaxAttemptsPerIpPerHour = "100000"
    $env:SignIn__MaxCodesPerEmailPerHour = "1000"
    $env:Sharing__InviteAcceptsPerIpPerHour = "100000"

    $project = Join-Path $root "src/Chaos.Server/Chaos.Server.csproj"
    dotnet build $project -c Release | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Chaos.Server did not build." }

    $created = $false
    for ($attempt = 1; $attempt -le 30 -and -not $created; $attempt++) {
        wslc exec $pg psql -U postgres -c "CREATE DATABASE chaos" 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { $created = $true } else { Start-Sleep -Seconds 1 }
    }
    if (-not $created) { throw "The chaos database could not be created." }

    $migrated = $false
    for ($attempt = 1; $attempt -le 30 -and -not $migrated; $attempt++) {
        $env:ConnectionStrings__chaos = $connection
        dotnet run --project $project -c Release --no-build -- migrate 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { $migrated = $true } else { Start-Sleep -Seconds 2 }
    }
    if (-not $migrated) { throw "The database could not be migrated." }

    Write-Host "Starting Chaos.Server on port $ServerPort..."
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$ServerPort"
    $log = Join-Path $root "tests/Chaos.Api.Conformance/server.log"
    $server = Start-Process dotnet -ArgumentList @("run", "--project", $project, "-c", "Release", "--no-build", "--no-launch-profile") `
        -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden

    $ready = $false
    for ($attempt = 1; $attempt -le 60 -and -not $ready; $attempt++) {
        try { $ready = (Invoke-WebRequest "http://127.0.0.1:$ServerPort/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { Start-Sleep -Seconds 1 }
    }
    if (-not $ready) { throw "Chaos.Server did not become ready. See $log." }

    $env:CHAOS_CONFORMANCE_BASE_URL = "http://127.0.0.1:$ServerPort"
    $env:CHAOS_CONFORMANCE_MAILBOX = "mailpit:http://127.0.0.1:$MailHttpPort"

    if ($KeepRunning) {
        Write-Host "Stack is up. Run the suite with:"
        Write-Host "  `$env:CHAOS_CONFORMANCE_BASE_URL='$env:CHAOS_CONFORMANCE_BASE_URL'; `$env:CHAOS_CONFORMANCE_MAILBOX='$env:CHAOS_CONFORMANCE_MAILBOX'"
        Write-Host "  dotnet test tests/Chaos.Api.Conformance -c Release"
        Write-Host "Stop it with: wslc rm -f $pg $mail; Stop-Process -Id $($server.Id)"
        $server = $null
        return
    }

    $arguments = @("test", (Join-Path $root "tests/Chaos.Api.Conformance"), "-c", "Release")
    if ($Filter) { $arguments += @("--", "--treenode-filter", $Filter) }
    & dotnet @arguments
    exit $LASTEXITCODE
}
finally {
    if (-not $KeepRunning) { Stop-Stack }
}
