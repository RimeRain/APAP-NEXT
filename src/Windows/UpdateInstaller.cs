using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Apap.Core;
using Microsoft.Win32;

namespace Apap.Windows;

public static class UpdateInstaller
{
    // The ZIP updater replaces binaries without running Inno Setup. Repair only this installation's entry.
    public static bool SyncInstalledVersion(string version)
    {
        if (!Published) return true;
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\APAP-NEXT_is1";
        try
        {
            using var entry = Registry.CurrentUser.OpenSubKey(key, writable: true);
            if (entry?.GetValue("InstallLocation") is not string path ||
                !Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                    StringComparison.OrdinalIgnoreCase)) return true;
            if (entry.GetValue("DisplayVersion") as string != version) entry.SetValue("DisplayVersion", version);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool Published => Path.GetFileName(Environment.ProcessPath) == "APAP-NEXT.exe" &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, "SHA256SUMS.txt"));

    public static void Launch(string zip, AppRelease release, string data, string failure, CancellationToken cancel)
    {
        if (!Published) throw new DataError("update.source");
        var destination = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var relative = Path.GetRelativePath(destination, data);
        if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("..\\", StringComparison.Ordinal)))
            throw new DataError("update.dataInside");

        using var stream = File.OpenRead(zip);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new DataError("update.invalid");
        stream.Position = 0;
        var stage = Directory.CreateTempSubdirectory("APAP-NEXT-").FullName;
        try
        {
            ZipFile.ExtractToDirectory(stream, stage);
            var source = Path.Combine(stage, "APAP-NEXT");
            if (!File.Exists(Path.Combine(source, "APAP-NEXT.exe")) || !File.Exists(Path.Combine(source, "SHA256SUMS.txt")) ||
                AssemblyName.GetAssemblyName(Path.Combine(source, "APAP-NEXT.dll")).Version?.ToString(3) != release.Version)
                throw new DataError("update.invalid");
            var logs = Directory.CreateDirectory(Path.Combine(data, "logs"));
            var launch = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", Script }
            };
            // Paths and translated text are data, never interpolated into the script.
            launch.Environment["APAP_OLD_PID"] = Environment.ProcessId.ToString();
            launch.Environment["APAP_STAGE"] = stage;
            launch.Environment["APAP_DEST"] = destination;
            launch.Environment["APAP_DATA"] = Path.TrimEndingDirectorySeparator(data);
            launch.Environment["APAP_LOG"] = Path.Combine(logs.FullName, "update.log");
            launch.Environment["APAP_FAILURE"] = failure;
            cancel.ThrowIfCancellationRequested();
            using var process = Process.Start(launch) ?? throw new DataError("update.launchFailed");
        }
        catch
        {
            Directory.Delete(stage, true);
            throw;
        }
    }

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $log = $env:APAP_LOG
        try {
            Set-Content -LiteralPath $log -Encoding UTF8 -Value (Get-Date -Format s)
            $old = Get-Process -Id $env:APAP_OLD_PID -ErrorAction SilentlyContinue
            if ($old -and !$old.WaitForExit(60000)) { throw 'Exit timeout' }
            $src = Join-Path $env:APAP_STAGE 'APAP-NEXT'
            $dst = $env:APAP_DEST
            $copy = Join-Path ([Environment]::SystemDirectory) 'robocopy.exe'
            & $copy $src $dst /E /IS /IT /R:5 /W:1 /XJ /NFL /NDL /NP /XD 'local' | Out-Null
            $rc = $LASTEXITCODE
            Add-Content -LiteralPath $log -Encoding UTF8 -Value ('robocopy: ' + $rc)
            if ($rc -ge 8) { throw 'Copy failed' }
            $exe = Join-Path $dst 'APAP-NEXT.exe'
            $profilePath = $env:APAP_DATA.Replace('\', '/')
            $argsText = '--data ' + [char]34 + $profilePath + [char]34
            Start-Process -FilePath $exe -WorkingDirectory $dst -ArgumentList $argsText
            Add-Content -LiteralPath $log -Encoding UTF8 -Value 'Restarted'
        } catch {
            Add-Content -LiteralPath $log -Encoding UTF8 -Value $_.Exception.Message -ErrorAction SilentlyContinue
            Add-Type -AssemblyName PresentationFramework
            [System.Windows.MessageBox]::Show(($env:APAP_FAILURE + [Environment]::NewLine + $log), 'APAP NEXT')
        } finally {
            Remove-Item -LiteralPath $env:APAP_STAGE -Recurse -Force -ErrorAction SilentlyContinue
        }
        """;
}
