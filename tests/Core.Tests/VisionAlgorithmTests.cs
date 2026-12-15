using ApapNext.Core;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class VisionAlgorithmTests
{
    [Fact]
    public void TemplateMatcher_FindsSubImageAndRejectsMismatch()
    {
        // Build 16x16 dark frame with a distinct 4x4 bright cyan patch at (7, 5)
        var frameBuf = new byte[16 * 16 * 4];
        var tplBuf = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var tIdx = (y * 4 + x) * 4;
                tplBuf[tIdx] = 240; tplBuf[tIdx + 1] = 220; tplBuf[tIdx + 2] = 40; tplBuf[tIdx + 3] = 255;

                var fIdx = ((5 + y) * 16 + (7 + x)) * 4;
                frameBuf[fIdx] = 240; frameBuf[fIdx + 1] = 220; frameBuf[fIdx + 2] = 40; frameBuf[fIdx + 3] = 255;
            }
        }

        var frame = new FramePacket(1, 100, 16, 16, frameBuf);
        var tpl = new TemplateImage("cyan_patch", 4, 4, tplBuf);

        var match = TemplateMatcher.FindBestMatch(frame, tpl, threshold: 0.95);
        Assert.True(match.Found);
        Assert.Equal(1.0, match.Score, 6);
        Assert.Equal(new PixelRect(7, 5, 4, 4), match.Bounds);
        Assert.Equal(new PixelPoint(9, 7), match.Center);

        // Non-matching solid red template
        var redTpl = new byte[4 * 4 * 4];
        for (var i = 0; i < redTpl.Length; i += 4)
        {
            redTpl[i] = 0; redTpl[i + 1] = 0; redTpl[i + 2] = 255; redTpl[i + 3] = 255;
        }
        var miss = TemplateMatcher.FindBestMatch(frame, new TemplateImage("red", 4, 4, redTpl), threshold: 0.85);
        Assert.False(miss.Found);
    }

    [Fact]
    public void ScreenClassifier_EvaluatesByPriorityAndFallsBack()
    {
        var classifier = new ScreenClassifier();
        classifier.AddRule("World", 10, (_, _) => true);
        classifier.AddRule("Popup", 50, (_, text) => ExclusiveTextMatcher.Matches(text, new[] { "确认" }));

        var dummyFrame = new FramePacket(1, 0, 2, 2, new byte[16]);
        Assert.Equal("Popup", classifier.Classify(dummyFrame, "请确认退出"));
        Assert.Equal("World", classifier.Classify(dummyFrame, "大世界"));
        Assert.Equal("Unknown", classifier.Classify(null));
    }

    [Fact]
    public void TemplateCatalog_MatchesWithinNormalizedRoi()
    {
        var frameBuf = new byte[20 * 20 * 4];
        var tplBuf = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var tIdx = (y * 4 + x) * 4;
                tplBuf[tIdx] = 50; tplBuf[tIdx + 1] = 230; tplBuf[tIdx + 2] = 90; tplBuf[tIdx + 3] = 255;
                var fIdx = ((12 + y) * 20 + (12 + x)) * 4;
                frameBuf[fIdx] = 50; frameBuf[fIdx + 1] = 230; frameBuf[fIdx + 2] = 90; frameBuf[fIdx + 3] = 255;
            }
        }

        var catalog = new TemplateCatalog();
        catalog.Register(new TemplateEntry("btn_claim", new TemplateImage("btn_claim", 4, 4, tplBuf), RoiX: 0.5, RoiY: 0.5, RoiW: 0.5, RoiH: 0.5, Threshold: 0.95));

        var frame = new FramePacket(1, 0, 20, 20, frameBuf);
        var hit = catalog.Match("btn_claim", frame);
        Assert.True(hit.Found);
        Assert.Equal(new PixelPoint(14, 14), hit.Center);
        Assert.False(catalog.Match("missing_id", frame).Found);
    }
}
