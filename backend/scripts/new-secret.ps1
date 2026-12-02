# Prints a cryptographically random secret (48 bytes, URL-safe base64) for JWT_SIGNING_KEY / GAME_SERVER_KEY / POSTGRES_PASSWORD.
# Works on Windows PowerShell 5.1 and PowerShell 7.
$bytes = New-Object byte[] 48
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
[Convert]::ToBase64String($bytes).Replace('+','-').Replace('/','_').TrimEnd('=')
