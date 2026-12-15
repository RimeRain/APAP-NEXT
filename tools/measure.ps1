#Requires -Version 7.4
[CmdletBinding()]
param([string]$Cloc = 'cloc', [string]$Perl = 'perl')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Split-Path $PSScriptRoot)
try {
    $command = $Cloc
    $flags = @('--exclude-dir=bin,obj,node_modules,dist', '--include-ext=cs,ts,tsx,css,mjs,html,ps1', '--quiet')
    if ($Cloc -like '*.pl') {
        $command = $Perl
        $flags = @($Cloc) + $flags
    }
    Write-Host '交付源码与工具'
    & $command @flags src web/src web/scripts web/vite.config.ts web/index.html tools
    Write-Host '纯算法测试'
    & $command @flags tests
}
finally { Pop-Location }
