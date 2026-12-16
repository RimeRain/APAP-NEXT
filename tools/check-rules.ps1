#Requires -Version 7.4
# Deterministic checks only. The behavioural review still requires the evidence in rules/.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$issues = [Collections.Generic.List[string]]::new()
$files = foreach ($dir in 'src','tests','tools','web/src','web/scripts') {
    Get-ChildItem -LiteralPath (Join-Path $root $dir) -Recurse -File |
        Where-Object { $_.Extension -in '.cs','.ts','.tsx','.css','.mjs','.ps1' -and
            $_.FullName -notmatch '[/\\](obj|bin|node_modules|dist)[/\\]' }
}
foreach ($file in $files) {
    $path = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\','/')
    $lines = [IO.File]::ReadAllLines($file.FullName)
    if ($lines.Count -gt 800) { $issues.Add("$path 超过 800 行，请按职责拆分") }
    $checks = @{}
    if ($path -like 'tests/*' -or $path -like 'web/scripts/*.test.mjs') {
        $checks['C5 离线测试'] = '\b(IActivity|RunContext|Engine|GameSession|Scene|Frame|SqliteConnection|RunJournal|localStorage|Mock|FakeInput)\b|\b(File|Directory)\.'
    }
    if ($path -like 'src/*.cs') {
        if ($path -notlike 'src/Windows/*') {
            $checks['设备出口'] = '\[(DllImport|LibraryImport)\b'
        }
        if ($path -like 'src/Core/*') {
            $checks['核心依赖'] = '\bApap\.(Games|Plugins|Desktop|Windows)\b|"ap\.(world|menu|map)"|"discovery\.(egg|special)"|"patrol[:."]'
        }
        if ($path -like 'src/Games/*') { $checks['游戏依赖'] = '\bApap\.(Plugins|Desktop)\b' }
        if ($path -match '^src/Plugins/([^/]+)/') {
            $plugin = [regex]::Escape($Matches[1])
            $checks['插件依赖'] = '\bApap\.(Windows|Desktop|Plugins\.(?!' + $plugin + '\b))'
        }
    }
    if ($path -match '^(src|web/src)/.+\.(cs|ts|tsx)$') {
        $checks['C9/C10 文本来源'] = '[\u4e00-\u9fff]'
    }
    if ($path -match '^src/(Plugins/|Windows/(Capture|GpuCapture|GameDevice|InputLoop)\.cs|Games/.*/(Movement|GroundTravel|Positioning|GameSession|DiscoverySurvey|GameVision)\.cs)') {
        $checks['C6 控制循环写盘'] = '\b(File\.(Write|Append|Create)|FileStream\b|StreamWriter\b|JsonFile\.Save\()'
    }
    if (!$checks.Count) { continue }
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i].TrimStart() -replace '/\*.*?\*/',''
        if ($file.Name -eq 'DiscoveryArchive.cs') {
            if ($line -match '^public void Capture\(') {
                $checks['C6 采样'] = '\b(File\.|Directory\.Create|FileStream\b|JsonSerializer\.|ToBytes\()'
            }
            if ($lines[$i] -match '^    \}$') { $checks.Remove('C6 采样') }
        }
        if ($line -match '^(//|/\*|\*|\{/\*)') { continue }
        foreach ($entry in $checks.GetEnumerator()) {
            if ($line -cmatch $entry.Value) { $issues.Add(("{0}:{1} {2}" -f $path,($i+1),$entry.Key)) }
        }
    }
}
if ($issues.Count) { throw ($issues -join [Environment]::NewLine) }
Write-Host "已核查 $($files.Count) 个源码文件的行数、依赖与测试边界、文案及部分写盘调用。其余项目需按立项报告复核。"
