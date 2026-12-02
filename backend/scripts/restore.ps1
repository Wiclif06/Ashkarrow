# Restores a dump created by backup.ps1. Stop the game servers first: this REPLACES the current data.
param([Parameter(Mandatory)][string]$File)
$ErrorActionPreference = "Stop"
$File = (Resolve-Path $File).Path
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    docker compose stop api
    docker compose cp $File db:/tmp/restore.dump
    docker compose exec -T db pg_restore -U ashkarrow -d ashkarrow --clean --if-exists --single-transaction /tmp/restore.dump
    if ($LASTEXITCODE -ne 0) { throw "pg_restore failed" }
    docker compose exec -T db rm -f /tmp/restore.dump
    docker compose start api
} finally { Pop-Location }
Write-Output "Restored from $File"
