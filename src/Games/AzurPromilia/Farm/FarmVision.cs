using Apap.Core;
using Apap.Games.AzurPromilia.Base;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>
/// Prepares each frame for the farm detectors and keeps the special kibo confirmation. Every
/// detector works on the same 1920 x 1080 copy, so all of them share one coordinate system.
/// </summary>
internal sealed class FarmVision : IDisposable
{
    private readonly FarmTemplates _templates;
    private readonly SpecialKibo _special;
    private readonly ConfirmTracker _confirm = new(4, 3);
    private Mat? _frame;
    private readonly Mat _bgr = new(), _scaled = new();

    public FarmVision(string locale)
    {
        _templates = new(locale);
        _special = new(_templates.Special);
    }

    public FarmTemplates Templates => _templates;
    public bool NameplatesAvailable => _templates.Nameplates.Length > 0;

    /// <summary>The last prepared frame as 1920 x 1080 BGR. It is replaced by the next Prepare.</summary>
    public Mat? Frame1080 => _frame;

    /// <summary>Stretches the client area to 1920 x 1080. False when the frame has no usable picture.</summary>
    public bool Prepare(Frame frame)
    {
        _frame = null;
        if (frame.Content.Width < 2 || frame.Content.Height < 2) return false;
        using var view = frame.View();
        using var area = view.Crop(frame.Content);
        Cv2.CvtColor(area, _bgr, ColorConversionCodes.BGRA2BGR);
        if (frame.Content is { Width: 1920, Height: 1080 }) _frame = _bgr;
        else
        {
            Cv2.Resize(_bgr, _scaled, new Size(1920, 1080), 0, 0, InterpolationFlags.Linear);
            _frame = _scaled;
        }
        return true;
    }

    /// <summary>One vote per frame. Keep the fast screen fallback when the shared scanner has no target.</summary>
    public SpecialHit Watch(IconHit? candidate)
    {
        var hit = candidate is { } icon ? new SpecialHit(true, "farmShiny.hit.minimap", icon.Score) :
            _frame is null ? SpecialHit.Miss : _special.Detect(_frame);
        return _confirm.ConfirmCurrent(hit.Detected) ? hit : SpecialHit.Miss;
    }

    // A stale minimap invalidates votes, but combat still needs the prepared world picture.
    public void ResetVotes() => _confirm.Reset();

    /// <summary>A menu, a popup or a lost picture interrupts the frame sequence: start the window over.</summary>
    public void ResetConfirm()
    {
        ResetVotes();
        _frame = null;
    }

    public void Dispose()
    {
        _bgr.Dispose();
        _scaled.Dispose();
        _templates.Dispose();
    }
}
