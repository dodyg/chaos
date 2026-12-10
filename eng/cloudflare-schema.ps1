# Adds a D1 schema migration (CLOUDFLARE.md, CF4).
#
#   pwsh eng/cloudflare-schema.ps1 -Name AddWebSessions
#   (queries only, after editing Queries: dotnet run --project src/Chaos.Cloudflare.Schema -c Release -- generate-queries)
#
# 1. dotnet ef migrations add <Name> on src/Chaos.Cloudflare.Schema (the EF Core SQLite model of D1).
# 2. Builds it and writes src/Chaos.Cloudflare/migrations/NNNN_<name>.sql (the delta from the previous migration, without
#    the EF history table or BEGIN/COMMIT). Regenerates src/Chaos.Cloudflare/Data/D1Queries.g.cs. Apply it with cf d1 migrations apply <database id> --local (the id is in cloudflare.config.ts).
param(
    [Parameter(Mandatory = $true)][string]$Name
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $project = "src/Chaos.Cloudflare.Schema"
    dotnet tool restore | Out-Null
    dotnet ef migrations add $Name --project $project --output-dir Migrations
    if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations add failed." }
    dotnet build $project -c Release | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "The schema project did not build." }
    dotnet run --project $project -c Release --no-build -- generate-migration
    if ($LASTEXITCODE -ne 0) { throw "generate-migration failed." }
    dotnet run --project $project -c Release --no-build -- generate-queries
    if ($LASTEXITCODE -ne 0) { throw "generate-queries failed." }
}
finally {
    Pop-Location
}
