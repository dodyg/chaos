# Runs the black-box API conformance suite (CLOUDFLARE.md, CF2) against the Cloudflare Worker in local development.
#
# Resets the local D1 state, applies the migrations with --local, starts `cf dev` (the dev outbox is switched on in .dev.vars),
# waits for the port, runs tests/Chaos.Api.Conformance and stops what it started. It touches only local state under
# .cloudflare/state; it never touches a remote database and never deploys.
#
# The Worker reads CHAOS_DEV_OUTBOX=1 and the raised limits CHAOS_SIGNIN_IP_PER_HOUR, CHAOS_INVITE_IP_PER_HOUR and CHAOS_INVITE_ACCOUNT_PER_HOUR from
# src/Chaos.Cloudflare/.dev.vars (see .dev.vars.example); cf dev passes on only the names cloudflare.config.ts declares.
#
#   pwsh eng/conformance-worker.ps1                 # reset, migrate, start, run, stop
#   pwsh eng/conformance-worker.ps1 -KeepRunning    # leave the Worker up and print how to run the suite by hand
#   pwsh eng/conformance-worker.ps1 -Filter "/*/*/AuthTests/*"      # a TUnit tree-node filter
#   pwsh eng/conformance-worker.ps1 -NoReset        # keep the local D1 data from the last run
#
# Until the Worker exists (CF3 onward) this stops early and says what is missing: that is the expected state, not a test result.
param(
    [switch]$KeepRunning,
    [switch]$NoReset,
    [string]$Filter,
    [string]$Project = "src/Chaos.Cloudflare",
    [int]$Port = 8787,
    # The local D1 database id in cloudflare.config.ts (cf d1 migrations apply takes an id, not a name).
    [string]$DatabaseId = "00000000-0000-4000-8000-000000000001"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$worker = Join-Path $root $Project
$config = Join-Path $worker "cloudflare.config.ts"
$devVars = Join-Path $worker ".dev.vars"
$log = Join-Path $root "tests/Chaos.Api.Conformance/worker.log"
$process = $null

function Stop-Worker {
    if ($script:process -and -not $script:process.HasExited) {
        # cf dev starts workerd under node: stop the whole tree.
        & taskkill /F /T /PID $script:process.Id 2>&1 | Out-Null
    }
}

function Invoke-Cf([string[]]$Arguments) {
    Push-Location $worker
    try {
        & npx cf @Arguments
        if ($LASTEXITCODE -ne 0) { throw "cf $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
    }
    finally { Pop-Location }
}

try {
    if (-not (Test-Path $config)) {
        Write-Host "The Worker is not built yet: $Project/cloudflare.config.ts does not exist (it arrives with CF3 and later packages)."
        Write-Host "Nothing was started and no tests ran. Skipped is not passed."
        exit 3
    }

    if (-not (Select-String -Path $config -SimpleMatch "id: `"$DatabaseId`"" -Quiet)) { throw "cloudflare.config.ts has no D1 database with id $DatabaseId (the local one)." }
    $migrations = Join-Path $worker "migrations"
    if (-not (Test-Path $migrations)) { throw "The migrations folder $migrations does not exist." }
    if (-not (Test-Path $devVars) -or -not (Select-String -Path $devVars -Pattern '^CHAOS_DEV_OUTBOX=1\s*$' -Quiet)) {
        throw "$devVars must set CHAOS_DEV_OUTBOX=1 (and, for the whole suite, CHAOS_SIGNIN_IP_PER_HOUR, CHAOS_INVITE_IP_PER_HOUR and CHAOS_INVITE_ACCOUNT_PER_HOUR to 100000). See .dev.vars.example."
    }

    if (-not $NoReset) {
        $state = Join-Path $worker ".cloudflare/state"
        if (Test-Path $state) {
            # Local only: this is the miniflare copy, never the real database.
            Remove-Item -Recurse -Force $state
            Write-Host "Reset local D1 state."
        }
    }

    Write-Host "Applying migrations to local D1 ($DatabaseId)..."
    Invoke-Cf @("d1", "migrations", "apply", $DatabaseId, "--local")

    Write-Host "Starting cf dev on port $Port..."
    $argumentLine = "cf dev --port $Port"
    $process = Start-Process npx.cmd -ArgumentList $argumentLine -WorkingDirectory $worker -PassThru `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden

    $ready = $false
    for ($attempt = 1; $attempt -le 180 -and -not $ready; $attempt++) {
        if ($process.HasExited) { throw "cf dev exited early. See $log." }
        # Any HTTP answer means the Worker is listening; the suite decides what the answers should be.
        try { $ready = (Invoke-WebRequest "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -gt 0 }
        catch { Start-Sleep -Seconds 1 }
    }
    if (-not $ready) { throw "The Worker did not answer on port $Port. See $log." }

    $env:CHAOS_CONFORMANCE_BASE_URL = "http://127.0.0.1:$Port"
    $env:CHAOS_CONFORMANCE_MAILBOX = "worker-outbox:http://127.0.0.1:$Port"

    if ($KeepRunning) {
        Write-Host "The Worker is up. Run the suite with:"
        Write-Host "  `$env:CHAOS_CONFORMANCE_BASE_URL='$env:CHAOS_CONFORMANCE_BASE_URL'; `$env:CHAOS_CONFORMANCE_MAILBOX='$env:CHAOS_CONFORMANCE_MAILBOX'"
        Write-Host "  dotnet test tests/Chaos.Api.Conformance -c Release"
        Write-Host "Stop it with: taskkill /F /T /PID $($process.Id)"
        $process = $null
        return
    }

    $arguments = @("test", (Join-Path $root "tests/Chaos.Api.Conformance"), "-c", "Release")
    if ($Filter) { $arguments += @("--", "--treenode-filter", $Filter) }
    & dotnet @arguments
    exit $LASTEXITCODE
}
finally {
    if (-not $KeepRunning) { Stop-Worker }
}
