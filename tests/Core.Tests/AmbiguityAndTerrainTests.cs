using System;
using System.IO;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class AmbiguityAndTerrainTests
{
    [Fact]
    public void OpenCvVision_MatchTemplateWithAmbiguityCheck_RejectsRepeatedTexture()
    {
        var frameBuf = new byte[32 * 32 * 4];
        var tplBuf = new byte[6 * 6 * 4];

        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                var b = (byte)(40 + x * 30);
                var g = (byte)(60 + y * 30);
                var r = (byte)((x + y) * 20);
                var tIdx = (y * 6 + x) * 4;
                tplBuf[tIdx] = b; tplBuf[tIdx + 1] = g; tplBuf[tIdx + 2] = r; tplBuf[tIdx + 3] = 255;

                // Place two identical copies at (4, 4) and (20, 20)
                var f1 = ((4 + y) * 32 + (4 + x)) * 4;
                var f2 = ((20 + y) * 32 + (20 + x)) * 4;
                frameBuf[f1] = b; frameBuf[f1 + 1] = g; frameBuf[f1 + 2] = r; frameBuf[f1 + 3] = 255;
                frameBuf[f2] = b; frameBuf[f2 + 1] = g; frameBuf[f2 + 2] = r; frameBuf[f2 + 3] = 255;
            }
        }

        var frame = new FramePacket(1, 0, 32, 32, frameBuf);
        var tpl = new TemplateImage("dup", 6, 6, tplBuf);
        var res = OpenCvVision.MatchTemplateWithAmbiguityCheck(frame, tpl, threshold: 0.90);

        Assert.False(res.Found);
        Assert.True(res.IsAmbiguous);
        Assert.True(res.SecondScore > 0.95);
    }

    [Fact]
    public void SproutValleyTerrainMap_LoadsRealNav2dPngAndQueriesWalkability()
    {
        var pngPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web", "public", "maps", "nav2d_sprout_valley.png"));
        Assert.True(File.Exists(pngPath));

        var map = SproutValleyTerrainMap.TryLoadFromPng(pngPath);
        Assert.NotNull(map);
        Assert.Equal(2200, map!.Width);
        Assert.Equal(2200, map.Height);

        var walkableCount = 0;
        for (var y = 0; y < 2200; y += 20)
            for (var x = 0; x < 2200; x += 20)
                if (map.IsWalkable(x, y)) walkableCount++;

        Assert.True(walkableCount > 500);
    }
}
