using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.ShinyFarm;

/// <summary>
/// One farm line, run as part of a <see cref="FarmBatch"/>. The first point of the route is where its
/// teleport lands. Every stop after it is cleared of mobs and every pass is flown over. The first
/// confirmed special kibo ends the line: a picture and a record are kept, and the line is held. A held
/// line is not run again, in any loop, until its record is resolved as caught or as a false alarm.
/// </summary>
internal sealed class FarmLine : IActivity
{
    private readonly GameSession _game;
    private readonly RunJournal _journal;
    private readonly Route _route;
    private readonly bool _held;
    private FarmEngine? _engine;
    private bool _checked, _missingPicture;
    private Func<bool>? _saveFind;
    private Task<bool>? _saving;

    public string Label => _route.Name;
    public string MapId => _route.MapId;
    /// <summary>A held line has nothing to do, so it has no goals to count.</summary>
    public int Count => _held ? 0 : Math.Max(0, _route.Points.Length - 1);
    /// <summary>Goals the line dealt with. One that gave up leaves the rest uncounted.</summary>
    public int Reached => _engine?.Index ?? 0;
    public bool FindSaved { get; private set; }
    /// <summary>Whether the line left its start. One that gave up before that did nothing.</summary>
    public bool Departed => _engine is { Departed: true };

    /// <param name="onCleared">Told where a combat point was cleared of mobs.</param>
    /// <param name="goalOffset">Where this line's goals start counting among the lines of a batch.</param>
    /// <exception cref="DataError">The route needs its start and at least one point after it.</exception>
    public FarmLine(Route route, GameSession game, RunJournal journal, FarmShots shots, Action<WorldPoint>? onCleared = null,
        int goalOffset = 0)
    {
        _route = route;
        _game = game;
        _journal = journal;
        // A held line is skipped every time. Its engine is never built.
        if (journal.OpenLines(FarmBatch.Id).Contains(route.Id))
        {
            _held = true;
            return;
        }
        if (route.SpatialVersion != null && route.IsPreviewOnly(game.Settings.EnableSpatialFlight)) return;
        var points = new FarmWaypoint[route.Points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var point = route.Points[i];
            // The start is not flown to. A stop is a combat point, a pass is flown over. Recorded heights
            // tell the engine how long to climb before setting off and when to lose height before a landing.
            points[i] = new(point.Position, route.CombatStop(point), HeightM: point.Altitude,
                ToleranceM: route.ArrivalRadius(i), Spatial: route.SpatialVersion == 1 ? point : null);
        }
        var engine = _engine = new FarmEngine(game, game.Settings, points, route.Points[0].Teleport, route.Points[0])
        { GoalOffset = goalOffset };
        engine.SpecialFound += (frame, hit, at) =>
        {
            // Input is already released. AdvanceAsync keeps the frame alive until this write finishes.
            _saving = Task.Run(() =>
            {
                string picture = shots.Keep(frame, FarmShots.Found);
                _missingPicture = picture.Length == 0;
                _saveFind = () => _journal.FoundSpecial(FarmBatch.Id, route.Id, DiscoveryVision.Special,
                    hit.Channel, at, picture, route.MapId);
                return _saveFind();
            });
        };
        // A failed mount is only worth a picture while the developer option is on.
        engine.MountFailure += frame =>
        {
            if (game.Settings.Developer) shots.Keep(frame, FarmShots.Mount);
        };
        engine.SpotCleared += at =>
        {
            _journal.NoteCleared(FarmBatch.Id, route.Id, at);
            onCleared?.Invoke(at);
        };
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (!_checked)
        {
            _checked = true;
            if (_held)
            {
                run.Log.Add("farmShiny.avoided");
                run.Status("farmShiny.avoided");
                return StepResult.Done;
            }
            if (_engine == null)
            {
                run.Fail("route.previewOnly");
                return StepResult.Unavailable;
            }
        }
        var step = _saving == null && _saveFind == null ? await _engine!.Step(frame, run, cancel).ConfigureAwait(false) : FarmStep.Shiny;
        switch (step)
        {
            case FarmStep.Running:
                return StepResult.Continue;
            case FarmStep.Review:
                run.Status("farmShiny.reviewHud");
                return StepResult.Review;
            case FarmStep.Shiny:
                bool saved = await (_saving ?? Task.Run(_saveFind!)).ConfigureAwait(false);
                _saving = null;
                if (_missingPicture) run.Warn("farmShiny.pictureFailed");
                if (!saved)
                {
                    run.Status("storage.writeFailed");
                    return StepResult.Review;
                }
                FindSaved = true;
                _saveFind = null;
                run.Log.Add("farmShiny.lineHeld", _route.Name);
                run.Status("farmShiny.lineHeld");
                return StepResult.Done;
            case FarmStep.Done:
                run.Log.Add("farmShiny.summary", $"{_engine!.SpotsCleared}/{_engine.SpotsSkipped}");
                return StepResult.Done;
            default:
                // The engine gave the line up and has recorded the reason. The line is named next to it.
                run.Log.Add("farmShiny.lineFailed", _route.Name);
                run.Warn("farmShiny.lineFailed");
                return StepResult.Unavailable;
        }
    }

    public void Reset()
    {
        _engine?.Interrupt();
        _game.Reset();
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _game.Dispose();
    }
}
