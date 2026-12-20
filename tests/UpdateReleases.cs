using System.Text.Json;
using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void UpdateReleases()
    {
        using var releases = JsonDocument.Parse("""
            [
              {"draft":true}, {"draft":false,"prerelease":true},
              {"draft":false,"prerelease":false,"tag_name":"obt"},
              {"draft":false,"prerelease":false,"tag_name":"v1.1.0","assets":[{"name":"source.zip"}]},
              {"draft":false,"prerelease":false,"tag_name":"v1.0.9","published_at":"","body":"","assets":[
                {"name":"APAP-NEXT-1.0.9-win-x64.zip","size":100}, {"name":"APAP-NEXT-1.0.9-win-x64.zip.sha256"}]},
              {"draft":false,"prerelease":false,"tag_name":"v1.0.10","published_at":"","body":"notes","assets":[
                {"name":"APAP-NEXT-1.0.10-win-x64.zip","size":200,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}]}
            ]
            """);
        var latest = AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 8));
        Check(latest is { Version: "1.0.10", Size: 200, Notes: "notes", Digest.Length: 64 }, "highest numeric Windows release");
        Check(AppUpdate.SelectRelease(releases.RootElement, new Version(1, 0, 10, 0)) == null, "no reinstall or downgrade");
    }
}
