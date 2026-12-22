using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void TextAndPacks()
    {
        string[] ok = ["领取", "Claim"];
        string[] stop = ["已领取", "已完成", "claimed", "disabled"];
        Check(TextMatch.Accepts("领 取", ok, stop, true), "whitespace");
        Check(!TextMatch.Accepts("已 领 取", ok, stop), "negative before substring");
        Check(!TextMatch.Accepts("CLAIMED", ok, stop), "case insensitive veto");
        Check(!TextMatch.Accepts("Claim now", ok, stop, true), "no inexact click");
        Check(TextMatch.Accepts("CLAIM", ok, stop, true), "exact");
        Check(!TextMatch.Accepts("", ok, stop), "empty OCR");
        Check(!TextMatch.Accepts("Claim disabled", ok, stop), "disabled");

        string[] bad = ["../x.json", "routes/../out.png", "CON.json", "/abs.json", "x.sh", "x.dll",
            "C:\\note.json", "no.ext", "a/b.png.exe", "dir\\evil.png", "routes/COM2.jpg", "nested//x.json"];
        foreach (var member in bad) Check(!PackFiles.ValidPath(member), "reject " + member);
        Check(PackFiles.ValidPath("routes/new-journey.json"), "content path");
        string hash = new('a', 64);
        var spec = new PackManifest("org.route", "1.1.2", "Path", "Author", "route", "test",
            "0.1.0", "map", new() { ["routes/new.json"] = hash });
        var host = new Version(0, 1, 0);
        PackFiles.Validate(spec, "test", host, "zh-CN");
        void Reject(PackManifest wrong)
        {
            try { PackFiles.Validate(wrong, "test", host, "zh-CN"); }
            catch (DataError) { _passed++; return; }
            throw new InvalidOperationException(wrong.Id);
        }
        Reject(spec with { Locale = "ja-JP" });
        Reject(spec with { Locale = "zh-TW" });
        PackFiles.Validate(spec with { Locale = "zh-TW" }, "test", host, "zh-CN", "zh-TW");
        PackFiles.Validate(spec with { MaxHost = "0.1.0" }, "test", new Version(0,1,0,0), "zh-CN");
        Reject(spec with { MinHost = "0.2.0" });
        Reject(spec with { MaxHost = "0.0.9" });
        Reject(spec with { Game = "other" });
        Reject(spec with { Type = "script" });
        Reject(spec with { Files = new() { ["routes/task.json"] = "no digest" } });
        Reject(spec with { Files = new() { ["routes/one.json"] = hash, ["routes/ONE.json"] = hash } });
        Reject(spec with { Files = new() { ["visual/common/file.png"] = hash } });
    }
}
