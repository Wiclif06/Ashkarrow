# Dumps the PostgreSQL database to backups/ashkarrow-<timestamp>.dump and keeps the newest N files.
# Schedule it with Windows Task Scheduler (see docs/INSTALACAO.md).
param([int]$Keep = 48)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $root "backups"
New-Item -ItemType Directory -Force $dir | Out-Null
$name = "ashkarrow-{0:yyyyMMdd-HHmmss}.dump" -f (Get-Date)
Push-Location $root
try {
    # Dump inside the container, then copy the binary file out (no shell redirection = no encoding corruption).
    docker compose exec -T db pg_dump -U ashkarrow -d ashkarrow -Fc -f "/tmp/$name"
    if ($LASTEXITCODE -ne 0) { throw "pg_dump failed" }
    docker compose cp "db:/tmp/$name" (Join-Path $dir $name)
    if ($LASTEXITCODE -ne 0) { throw "copy failed" }
    docker compose exec -T db rm -f "/tmp/$name"
} finally { Pop-Location }
if ((Get-Item (Join-Path $dir $name)).Length -eq 0) { throw "Backup file is empty" }
Get-ChildItem $dir -Filter "ashkarrow-*.dump" | Sort-Object Name -Descending | Select-Object -Skip $Keep | Remove-Item
Write-Output "Backup written: $(Join-Path $dir $name)"
