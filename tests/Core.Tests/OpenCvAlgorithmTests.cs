using System;
using ApapNext.Core;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class OpenCvAlgorithmTests
{
    [Fact]
    public void OpenCvVision_MatchTemplate_FindsExactPatch()
    {
        var frameBuf = new byte[32 * 32 * 4];
        var tplBuf = new byte[8 * 8 * 4];
        var rng = new Random(42);
        rng.NextBytes(frameBuf);
        for (var i = 3; i < frameBuf.Length; i += 4) frameBuf[i] = 255;

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var tIdx = (y * 8 + x) * 4;
                var valB = (byte)(x * 30 + 10);
                var valG = (byte)(y * 30 + 15);
                var valR = (byte)((x + y) * 15);
                tplBuf[tIdx] = valB; tplBuf[tIdx + 1] = valG; tplBuf[tIdx + 2] = valR; tplBuf[tIdx + 3] = 255;

                var fIdx = ((14 + y) * 32 + (11 + x)) * 4;
                frameBuf[fIdx] = valB; frameBuf[fIdx + 1] = valG; frameBuf[fIdx + 2] = valR; frameBuf[fIdx + 3] = 255;
            }
        }

        var frame = new FramePacket(1, 0, 32, 32, frameBuf);
        var tpl = new TemplateImage("patch", 8, 8, tplBuf);
        var hit = OpenCvVision.MatchTemplate(frame, tpl, threshold: 0.98);

        Assert.True(hit.Found);
        Assert.True(hit.Score >= 0.99);
        Assert.Equal(new PixelRect(11, 14, 8, 8), hit.Bounds);
    }

    [Fact]
    public void OpenCvVision_RegisterSubMap_RecoversCenterCoordinates()
    {
        const int mapW = 320, mapH = 320;
        var map = new byte[mapW * mapH];
        var rng = new Random(7);
        // Draw deterministic textured blocks/corners across map
        for (var k = 0; k < 240; k++)
        {
            var bx = rng.Next(10, mapW - 20);
            var by = rng.Next(10, mapH - 20);
            var bw = rng.Next(6, 16);
            var bh = rng.Next(6, 16);
            var shade = (byte)rng.Next(60, 250);
            for (var y = by; y < by + bh; y++)
                for (var x = bx; x < bx + bw; x++)
                    map[y * mapW + x] = shade;
        }

        const int qW = 140, qH = 140;
        const int originX = 72, originY = 64;
        var query = new byte[qW * qH];
        for (var y = 0; y < qH; y++)
            Buffer.BlockCopy(map, (originY + y) * mapW + originX, query, y * qW, qW);

        var reg = OpenCvVision.RegisterSubMap(map, mapW, mapH, query, qW, qH);
        Assert.True(reg.Success);
        Assert.InRange(reg.MapX, originX + qW * 0.5 - 2.0, originX + qW * 0.5 + 2.0);
        Assert.InRange(reg.MapY, originY + qH * 0.5 - 2.0, originY + qH * 0.5 + 2.0);
    }

    [Fact]
    public void OnnxClassifier_SoftmaxArgMax_ReturnsHighestProbability()
    {
        var pred = OnnxClassifier.SoftmaxArgMax(new[] { 1.0f, 3.0f, 1.0f });
        Assert.Equal(1, pred.ClassIndex);
        Assert.InRange(pred.Confidence, 0.78f, 0.80f);
    }
}

