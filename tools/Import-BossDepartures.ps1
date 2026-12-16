#Requires -Version 7.4
<#
.SYNOPSIS
  Build local departure calibration from the user's map and successful teleport observations.
  No screenshots, route IDs or session identifiers are copied.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [string]$DataRoot = (Join-Path $env:LOCALAPPDATA 'APAP-NEXT'),
    [ValidatePattern('^[a-z]{2,3}(-[a-zA-Z0-9]+)*$')][string]$Locale = 'zh-CN'
)
$ErrorActionPreference = 'Stop'
$Locale = [Globalization.CultureInfo]::GetCultureInfo($Locale).Name
function Read-LocalJson([string]$File) {
    Get-Content -LiteralPath $File -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
}
function Get-CoordinateMedian([double[]]$Values) {
    $ordered = @($Values | Sort-Object)
    $last = $ordered.Length - 1
    ($ordered[[math]::Floor($last/2)] + $ordered[[math]::Ceiling($last/2)]) / 2
}
function Convert-LocalPoint([double]$X, [double]$Y, $Atlas) {
    [ordered]@{
        x = ($Atlas.width / 2 + $X) * $Atlas.metersPerPixel
        y = ($Atlas.height / 2 - $Y) * $Atlas.metersPerPixel
    }
}

$history = Read-LocalJson (Join-Path $Source 'special_kibo_outputs/tp_observations.json')
foreach ($map in 'sprout_valley','felis') {
    $id = $map.Replace('_','-')
    $directory = Join-Path $DataRoot "maps/$id"
    $active = Join-Path $directory 'active.json'
    if (!(Test-Path -LiteralPath $active)) { continue }
    $atlas = (Read-LocalJson $active).data
    $config = Read-LocalJson (Join-Path $Source "assets/map/$map.json")
    $hash = (Get-FileHash -LiteralPath (Join-Path $Source "assets/map/$map.png") -Algorithm SHA256).Hash
    if ($atlas.id -ne $id -or $config.world_size[0] -ne $atlas.width -or $config.world_size[1] -ne $atlas.height -or
        $atlas.revision -ne $hash.Substring(0,32) -or $atlas.metersPerPixel -le 0) {
        throw "$id 底图不匹配，保留原配置。"
    }
    $sites = @(
        foreach ($boss in $config.bosses) {
            $ref = [string]::Format([cultureinfo]::InvariantCulture, '{0:F1},{1:F1}', $boss.x, $boss.y)
            $trials = @($history.maps[$map].teleporters[$ref].samples | Where-Object {
                $_.context.actual_teleport -eq $true -and $_.actual_player_xy.Count -eq 2 -and
                    $_.session_id
            } | Sort-Object -Property session_id -Unique)
            if ($trials.Count -lt 3) { continue }
            $x = Get-CoordinateMedian ($trials | ForEach-Object { $_.actual_player_xy[0] })
            $y = Get-CoordinateMedian ($trials | ForEach-Object { $_.actual_player_xy[1] })
            $close = @($trials | Where-Object {
                $dx = $_.actual_player_xy[0] - $x
                $dy = $_.actual_player_xy[1] - $y
                [math]::Sqrt($dx*$dx+$dy*$dy)*$atlas.metersPerPixel -le 8
            })
            if ($close.Count -lt 3 -or 3*$close.Count -lt 2*$trials.Count) { continue }
            [ordered]@{ name=$boss.name; pin=(Convert-LocalPoint $boss.x $boss.y $atlas)
                landing=(Convert-LocalPoint $x $y $atlas); samples=$close.Count }
        }
    )
    if (!$sites.Count) { Write-Warning "$id 缺少可信的首领落地记录。"; continue }
    $result = [ordered]@{ mapId=$id; locale=$Locale; revision=$atlas.revision; metersPerPixel=$atlas.metersPerPixel; sites=$sites }
    $destination = Join-Path $directory "departures.$Locale.json"
    $json = ConvertTo-Json $result -Depth 6
    if (Test-Path -LiteralPath $destination) {
        if ((Get-Content -LiteralPath $destination -Raw).Trim() -eq $json.Trim()) {
            Write-Output "$id 已是当前标定。"
            continue
        }
        Copy-Item -LiteralPath $destination -Destination "$destination.$(Get-Date -Format yyyyMMddHHmmssfff).bak"
    }
    $temporary = Join-Path $directory ([guid]::NewGuid().ToString('N')+'.tmp')
    [IO.File]::WriteAllText($temporary, $json, [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temporary, $destination, $true)
    Write-Output "$id · $($sites.Count) · $($sites.name -join '、')"
}
