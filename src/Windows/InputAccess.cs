using System.Runtime.InteropServices;

namespace APAPNext.Windows;

public sealed record InputAccess(int? Host, int? Target)
{
    public bool Allowed => Host >= Target;
    public string Message => Host == null || Target == null ? "无法读取进程权限，仅可采集"
        : Allowed ? "输入权限级别符合要求" : "游戏权限更高，仅可采集。需要输入时请以管理员身份重新启动本程序。";

    public static InputAccess Inspect(GameWindow game) => new(ReadLevel((uint)Environment.ProcessId), ReadLevel(game.Pid));

    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("advapi32")] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32")] private static extern bool GetTokenInformation(nint token, int kind, nint data, int size, out int needed);
    [DllImport("advapi32")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32")] private static extern nint GetSidSubAuthority(nint sid, uint index);

    private static int? ReadLevel(uint pid)
    {
        var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return null;
        nint token = 0, data = 0;
        try
        {
            if (!OpenProcessToken(process, 8, out token)) return null; // TOKEN_QUERY
            const int tokenIntegrityLevel = 25;
            GetTokenInformation(token, tokenIntegrityLevel, 0, 0, out var size);
            if (size <= 0) return null;
            data = Marshal.AllocHGlobal(size);
            if (!GetTokenInformation(token, tokenIntegrityLevel, data, size, out _)) return null;
            var sid = Marshal.ReadIntPtr(data);
            var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1u));
        }
        finally
        {
            if (data != 0) Marshal.FreeHGlobal(data);
            if (token != 0) CloseHandle(token);
            CloseHandle(process);
        }
    }
}
