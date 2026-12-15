#Requires -Version 7.4
# Install the exact SDK for this repository without modifying machine or user PATH.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$version = (Get-Content -LiteralPath "$root/global.json" -Raw | ConvertFrom-Json).sdk.version
$sha = '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '需要 Windows x64 PowerShell' }
$target = Join-Path $env:LOCALAPPDATA 'APAP-NEXT-SDK'
if (Test-Path -LiteralPath "$target/sdk/$version/dotnet.dll") {
    Write-Host "SDK $version 已安装在 $target"
    return
}
if (Test-Path -LiteralPath $target) { throw "目录已存在，请检查 $target" }
$cache = [IO.Directory]::CreateDirectory("$root/.work")
$zip = Join-Path $cache.FullName "dotnet-$version-win-x64.zip"
if (!(Test-Path -LiteralPath $zip) -or (Get-FileHash -LiteralPath $zip -Algorithm SHA512).Hash -ne $sha) {
    $url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
    curl.exe --retry 3 --fail --show-error --location --proto '=https' --proto-redir '=https' $url --output $zip
}
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA512).Hash -ne $sha) { throw 'SDK 归档摘要与锁定版本不符' }
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $target)
Write-Host "SDK $version 已安装在 $target"
