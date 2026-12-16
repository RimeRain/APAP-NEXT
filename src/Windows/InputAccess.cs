using Apap.Core;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    // Read only the elevation flag of the actual window owner. No input probe is sent.
    public static bool RequiresElevation(DeviceOptions options)
    {
        if (Elevated((uint)Environment.ProcessId) != false) return false;
        var window = WindowTarget.Find(options);
        return window != 0 && WindowTarget.TryMeasure(window, out var client) &&
            client.ProcessId != 0 && Elevated(client.ProcessId) == true;
    }

    private static bool? Elevated(uint pid)
    {
        const uint QueryLimitedInformation = 0x1000, TokenQuery = 8;
        const int TokenElevation = 20;
        using var process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out var token)) return null;
        using (token)
            return GetTokenInformation(token, TokenElevation, out var value, sizeof(int), out _) ? value != 0 : null;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint rights, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int information,
        out int value, int length, out int size);
}
