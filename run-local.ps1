# Ashkarrow - runs everything locally for testing:
#   1. creates a local development server key (local/dev-server-key.txt, never committed)
#   2. starts the backend (SQLite in local/) if it is not running yet
#   3. builds and opens the game
#
# Usage:  powershell -ExecutionPolicy Bypass -File run-local.ps1            (normal)
#         powershell -ExecutionPolicy Bypass -File run-local.ps1 -AutoTest  (scripted tour + screenshots in local/screens)
#         powershell -ExecutionPolicy Bypass -File run-local.ps1 -Server    (headless dedicated server)
param([switch]$AutoTest, [switch]$Server)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$local = Join-Path $root "local"
New-Item -ItemType Directory -Force $local | Out-Null

# 1. Development server key
$keyFile = Join-Path $local "dev-server-key.txt"
if (-not (Test-Path $keyFile)) {
    $bytes = New-Object byte[] 48
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [Convert]::ToBase64String($bytes).Replace('+','-').Replace('/','_').TrimEnd('=') | Out-File -Encoding ascii -NoNewline $keyFile
}
$key = (Get-Content $keyFile -Raw).Trim()
$env:ASHKARROW_SERVER_KEY = $key
$env:ASHKARROW_BACKEND = "http://localhost:5032"

# 2. Backend
function Test-Backend { try { (Invoke-RestMethod "$env:ASHKARROW_BACKEND/health" -TimeoutSec 2).status -eq "ok" } catch { $false } }
if (-not (Test-Backend)) {
    Write-Host "Iniciando backend..."
    $db = Join-Path $local "ashkarrow-dev.db"
    $logOut = Join-Path $local "backend.log"
    $logErr = Join-Path $local "backend.err.log"
    $psi = @{
        FilePath = "dotnet"
        ArgumentList = @("run", "--project", (Join-Path $root "backend/src/Ashkarrow.Api"), "--launch-profile", "http")
        RedirectStandardOutput = $logOut; RedirectStandardError = $logErr; WindowStyle = "Hidden"; PassThru = $true
    }
    $env:ConnectionStrings__Game = "Data Source=$db"
    $env:GameServer__ApiKeys__0__Name = "local-dev"
    $env:GameServer__ApiKeys__0__Key = $key
    $env:Jwt__SigningKey = $key   # stable tokens across backend restarts in development
    # Optional: local/owner-account.txt holds the account id (GUID) promoted to Owner (admin chat commands). Never committed.
    $ownerFile = Join-Path $local "owner-account.txt"
    if (Test-Path $ownerFile) { $env:Bootstrap__OwnerAccountId = (Get-Content $ownerFile -Raw).Trim() }
    $proc = Start-Process @psi
    $proc.Id | Out-File -Encoding ascii (Join-Path $local "backend.pid")
    for ($i = 0; $i -lt 90 -and -not (Test-Backend); $i++) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-Backend)) { throw "Backend não respondeu. Veja $logErr" }
    Write-Host "Backend pronto em $env:ASHKARROW_BACKEND (log: local/backend.log)"
} else {
    Write-Host "Backend já está rodando em $env:ASHKARROW_BACKEND"
}

# 3. Game
$godot = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter "Godot_v4*_mono_win64.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notmatch 'console' } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $godot) { throw "Godot 4 (.NET) não encontrado. Instale com: winget install GodotEngine.GodotEngine.Mono" }
$game = Join-Path $root "game"
# Third-party art is not stored in git: download (Poly Haven, CC0) and build the tree LODs on first run.
if (-not (Test-Path (Join-Path $game "assets/ph/textures"))) {
    Write-Host "Baixando arte CC0 do Poly Haven (~650 MB, só na primeira vez)..."
    node (Join-Path $root "tools/fetch-assets.mjs"); if ($LASTEXITCODE -ne 0) { throw "Falha ao baixar os assets." }
}
if (-not (Test-Path (Join-Path $game "assets/generated/trees"))) {
    Write-Host "Gerando árvores otimizadas..."
    node --max-old-space-size=12000 (Join-Path $root "tools/build-trees.mjs"); if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar as árvores." }
}
Write-Host "Compilando o jogo..."
dotnet build (Join-Path $game "Ashkarrow.csproj") -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar o jogo." }
if ($true) {
    Write-Host "Importando recursos (rápido quando nada mudou)..."
    # Godot logs harmless notes to stderr while importing; do not let PowerShell treat them as fatal.
    $ErrorActionPreference = "Continue"
    & ($godot.FullName -replace '\.exe$', '_console.exe') --headless --path $game --import 2>&1 | Out-Null
    $ErrorActionPreference = "Stop"
}
$userArgs = @()
if ($AutoTest) { $userArgs = @("--", "--autotest") }
if ($Server) { & ($godot.FullName -replace '\.exe$', '_console.exe') --headless --path $game -- --server; exit }
if ($AutoTest) {
    # Godot writes warnings to stderr; with ErrorActionPreference=Stop PowerShell would treat them as fatal and end the run.
    $ErrorActionPreference = "Continue"
    & ($godot.FullName -replace '\.exe$', '_console.exe') --path $game @userArgs
} else {
    Start-Process $godot.FullName -ArgumentList @("--path", "`"$game`"")
    Write-Host "Jogo aberto. Crie uma conta, escolha o personagem e clique em CONECTAR."
}
