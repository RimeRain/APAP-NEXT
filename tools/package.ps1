param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Version = "0.1.0"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$OutDir = Join-Path $RepoRoot "publish\apap-next-$Runtime"

if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

Push-Location (Join-Path $RepoRoot "web")
npm run build
Pop-Location

dotnet publish (Join-Path $RepoRoot "src\Desktop\Apap.Desktop.csproj") `
    -c $Configuration -r $Runtime --self-contained false `
    -o $OutDir --nologo

Copy-Item -Recurse -Force (Join-Path $RepoRoot "assets") (Join-Path $OutDir "assets")
New-Item -ItemType Directory -Force -Path (Join-Path $OutDir "web") | Out-Null
Copy-Item -Recurse -Force (Join-Path $RepoRoot "web\dist") (Join-Path $OutDir "web\dist")

$exePath = Join-Path $OutDir "Apap.Desktop.exe"
$exeHash = if (Test-Path $exePath) { (Get-FileHash $exePath -Algorithm SHA256).Hash.ToLowerInvariant() } else { "" }
$manifest = @{
    name = "APAP-NEXT"
    version = $Version
    runtime = $Runtime
    builtUtc = (Get-Date).ToUniversalTime().ToString("o")
    entryExecutable = "Apap.Desktop.exe"
    entrySha256 = $exeHash
} | ConvertTo-Json -Depth 4
Set-Content -Path (Join-Path $OutDir "version-manifest.json") -Value $manifest -Encoding UTF8
Write-Host "Published portable package to $OutDir"
