using System;
using ApapNext.Games.AzurPromilia;
using OpenCvSharp;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class PhaseCorrelateLocalizerTests
{
    [Fact]
    public void AnnularCosineWindow_IsZeroInsideInnerAndOutsideOuterRadius()
    {
        using var win = PhaseCorrelateLocalizer.BuildAnnularCosineWindow(166, 166, 83, 83, 30.0, 82.8, 12.0);
        Assert.Equal(0f, win.At<float>(83, 83));
        Assert.Equal(0f, win.At<float>(0, 0));
        Assert.True(win.At<float>(83, 83 + 55) > 0.95f);
    }

    [Fact]
    public void PhaseCorrelateLocalizer_RecoversKnownShiftWithinOnePixel()
    {
        using var refImg = new Mat(512, 512, MatType.CV_8UC3, Scalar.All(40));
        var rng = new Random(42);
        for (var i = 0; i < 120; i++)
        {
            var x = rng.Next(20, 492);
            var y = rng.Next(20, 492);
            var r = rng.Next(5, 22);
            var col = new Scalar(rng.Next(80, 240), rng.Next(80, 240), rng.Next(80, 240));
            Cv2.Circle(refImg, new Point(x, y), r, col, -1);
            Cv2.Line(refImg, new Point(x, y), new Point(Math.Clamp(x + 30, 0, 511), Math.Clamp(y - 20, 0, 511)), Scalar.All(220), 2);
        }

        using var loc = PhaseCorrelateLocalizer.CreateFromReferenceMat(refImg, scaleFromBigMap: 1.0, querySide: 166);

        // True center is (268, 248); prior is (256, 256) => expected shift (+12, -8)
        using var query = new Mat(refImg, new Rect(268 - 83, 248 - 83, 166, 166)).Clone();
        // Stamp a bright center arrow to simulate player marker inside inner exclusion radius
        Cv2.Circle(query, new Point(83, 83), 12, new Scalar(255, 255, 255), -1);

        var fix = loc.LocateFromMinimapPatch(query, priorRefX: 256.0, priorRefY: 256.0);
        Assert.True(fix.Accepted);
        Assert.Equal("PhaseF", fix.Backend);
        var (estRefX, estRefY) = loc.WorldToRefPixel(fix.WorldX, fix.WorldZ);
        Assert.InRange(Math.Abs(estRefX - 268.0), 0.0, 1.5);
        Assert.InRange(Math.Abs(estRefY - 248.0), 0.0, 1.5);
    }
}
