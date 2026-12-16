param([switch]$Smoke, [switch]$Run)

$ErrorActionPreference = 'Stop'
Push-Location "$PSScriptRoot/.."
try {
  npm.cmd --prefix web ci --no-fund
  if ($LASTEXITCODE) { throw 'npm ci failed' }
  npm.cmd --prefix web run build
  if ($LASTEXITCODE) { throw 'Web build failed' }
  dotnet build APAPNext.slnx -c Release
  if ($LASTEXITCODE) { throw 'Solution build failed' }
  dotnet run --project tests/APAPNext.Tests -c Release --no-build
  if ($LASTEXITCODE) { throw 'Core checks failed' }

  $exe = 'src/Desktop/bin/Release/net10.0-windows10.0.19041.0/APAPNext.Desktop.exe'
  if ($Smoke) {
    $app = Start-Process $exe -ArgumentList '--smoke' -PassThru
    try {
      $deadline = (Get-Date).AddSeconds(30)
      do {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
        if ($app.HasExited) { throw 'Desktop exited before IPC reply' }
        if ($app.MainWindowTitle -like 'APAP-Next *Hello World!') {
          Write-Host "IPC smoke passed: $($app.MainWindowTitle)"
          break
        }
        if ((Get-Date) -gt $deadline) { throw "IPC timeout: $($app.MainWindowTitle)" }
      } while ($true)
    } finally {
      if (!$app.HasExited) {
        $null = $app.CloseMainWindow()
        if (!$app.WaitForExit(3000)) { $app.Kill() }
      }
    }
  }
  if ($Run) { Start-Process $exe }
} finally {
  Pop-Location
}
