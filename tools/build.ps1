#Requires -Version 7.4
[CmdletBinding()]
param([switch]$CheckOnly)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '需要 Windows x64 PowerShell' }
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content -LiteralPath "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$sdk = Join-Path $env:LOCALAPPDATA 'APAP-NEXT-SDK'
$oldPath = $env:PATH
$oldRoot = $env:DOTNET_ROOT
$optOut = $env:DOTNET_CLI_TELEMETRY_OPTOUT
Push-Location -LiteralPath $root
try {
    if (Test-Path -LiteralPath "$sdk/dotnet.exe") {
        $env:DOTNET_ROOT = $sdk
        $env:PATH = "$sdk;$oldPath"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Write-Host "APAP NEXT $version | .NET $(dotnet --version) | Node $(node --version) | npm $(npm.cmd --version)"
    Push-Location -LiteralPath "$root/web"
    try {
        npm.cmd ci --no-fund --no-audit --ignore-scripts
        npm.cmd test
        npm.cmd run build
    }
    finally { Pop-Location }

    dotnet restore APAP-NEXT.slnx --locked-mode -p:Configuration=Release -p:SelfContained=true
    dotnet build APAP-NEXT.slnx -c Release --no-restore -warnaserror -p:SelfContained=true -p:DebugType=None
    dotnet run -c Release --project tests --no-build -p:SelfContained=true
    dotnet run -c Release --project tools/DiscoveryCheck --no-build -p:SelfContained=true -- --self-test
    if ($CheckOnly) { return }

    $name = "APAP-NEXT-$version-win-x64"
    $out = Join-Path $root ("artifacts/" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    if (Test-Path -LiteralPath $out) { throw "输出目录已存在 $out" }
    $folder = [IO.Directory]::CreateDirectory("$out/APAP-NEXT").FullName
    dotnet publish src/Desktop/Desktop.csproj -c Release -r win-x64 --self-contained --no-build -p:DebugType=None -p:PublishSingleFile=false -p:PublishTrimmed=false -o $folder

    # Import libraries and IntelliSense XML are for development only.
    Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -like 'onnxruntime*.lib' -or $_.Name -like 'Microsoft.Web.WebView2.*.xml' } | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName
    }
    Copy-Item -LiteralPath "$root/README.md" -Destination $folder
    [void][IO.Directory]::CreateDirectory("$folder/docs")
    Get-ChildItem -LiteralPath "$root/docs" -Filter '*.md' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination "$folder/docs"
    }
    & "$PSScriptRoot/notices.ps1" -Destination $folder

    $files = Get-ChildItem -LiteralPath $folder -Recurse -File | Sort-Object FullName
    $hashes = foreach ($file in $files) {
        $rel = [IO.Path]::GetRelativePath($folder, $file.FullName).Replace('\','/')
        (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $rel
    }
    [IO.File]::WriteAllLines("$folder/SHA256SUMS.txt", [string[]]$hashes)
    & "$PSScriptRoot/verify.ps1" -Path $folder

    $zip = Join-Path $out "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$digest  $name.zip" + [Environment]::NewLine)
    & "$PSScriptRoot/verify.ps1" -Path $zip
    Write-Host $folder
    Write-Host $zip
    Write-Host "SHA-256 $digest"
}
finally {
    $env:PATH = $oldPath
    $env:DOTNET_ROOT = $oldRoot
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $optOut
    Pop-Location
}
