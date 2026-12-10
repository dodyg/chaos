# Builds and checks the Cloudflare Worker (CLOUDFLARE.md CF5, documented in README.md "Cloudflare backend"): the PWA for the Worker, the Worker in Release, the D1 migrations
# on an empty local database, and a dry-run deploy (cf) with the gzipped size. Not part of the solution build.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$worker = Join-Path $root 'src/Chaos.Cloudflare'

function Step($name, [scriptblock]$body) {
    Write-Host "== $name"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $body
    if ($LASTEXITCODE -ne 0) { throw "$name failed." }
    Write-Host ("   {0:n1}s" -f $watch.Elapsed.TotalSeconds)
}

Step 'PWA for Cloudflare' { Push-Location (Join-Path $root 'src/Chaos.Web'); try { npm run build:cloudflare } finally { Pop-Location } }
Step 'Worker (Release)' { dotnet build (Join-Path $worker 'Chaos.Cloudflare.csproj') -c Release -m:1 }
Step 'D1 migrations (empty local database)' {
    Push-Location $worker
    try {
        Remove-Item -Recurse -Force '.cloudflare/state' -ErrorAction SilentlyContinue
        npx cf d1 migrations apply 00000000-0000-4000-8000-000000000001 --local
    } finally { Pop-Location }
}
Step 'cf deploy --dry-run --mode staging' {
    Push-Location $worker
    try { npx cf deploy --dry-run --mode staging } finally { Pop-Location }
}

$bundle = Get-ChildItem (Join-Path $worker '.cloudflare/output') -Recurse -File | Where-Object { $_.Extension -in '.wasm', '.mjs', '.js' -and $_.FullName -notmatch '[\\/]assets[\\/]' }
$total = 0
foreach ($file in $bundle) {
    $input = [IO.File]::OpenRead($file.FullName)
    $memory = New-Object IO.MemoryStream
    $gzip = New-Object IO.Compression.GZipStream($memory, [IO.Compression.CompressionLevel]::Optimal, $true)
    $input.CopyTo($gzip); $gzip.Dispose(); $input.Dispose()
    $total += $memory.Length
}
Write-Host ("Worker bundle gzipped: {0:n0} KiB (free plan limit 3 MiB, paid 10 MiB)" -f ($total / 1KB))
