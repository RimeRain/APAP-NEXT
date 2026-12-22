#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Repository)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$revision = 'e0ef8532cfb42d5c50e0d99b64837c2761d1beb2'
$temp = [IO.Directory]::CreateTempSubdirectory('next-child-').FullName
$sdk = "$env:LOCALAPPDATA/APAP-NEXT-SDK/dotnet.exe"
if (!(Test-Path $sdk)) { $sdk = 'dotnet' }
try {
    git -C $Repository archive --format=zip "--output=$temp/source.zip" $revision LICENSE native/ApapChildSessionHost
    Expand-Archive "$temp/source.zip" "$temp/source"
    $src = "$temp/source/native/ApapChildSessionHost"
    # Unreferenced in this revision; calls an absent EnvironmentService.IsDisconnected.
    $build = [IO.Directory]::CreateDirectory("$temp/build").FullName
    Get-ChildItem "$src/*.cs" -Exclude UuConsole.cs | Copy-Item -Destination $build
    $project = Get-Content "$src/ApapChildSessionHost.csproj" -Raw
    $project.Replace('net8.0-windows','net10.0-windows').Replace('Version="8.0.0"','Version="10.0.0"').
        Replace('<PublishSingleFile>true','<PublishSingleFile>false').Replace('<SelfContained>false','<SelfContained>true') |
        Set-Content "$build/Host.csproj"
    & $sdk publish "$build/Host.csproj" -c Release -o "$temp/out"
    $files = foreach ($line in Get-Content "$PSScriptRoot/ChildHost.sha256") {
        $file = Join-Path "$temp/out" $line.Substring(66)
        if ((Get-FileHash $file).Hash -ne $line.Substring(0,64)) { throw "Unexpected host output: $file" }
        $file
    }
    $destination = [IO.Directory]::CreateDirectory("$PSScriptRoot/../.local/session/net10")
    Copy-Item $files -Destination $destination.FullName
    Copy-Item "$temp/source/LICENSE" -Destination $destination.Parent.FullName
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
