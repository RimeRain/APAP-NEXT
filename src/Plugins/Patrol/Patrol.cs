using Apap.Core;
using Apap.Games.AzurPromilia;
using System.Security.Cryptography;
using System.Text.Json;

namespace Apap.Plugins.Patrol;

public sealed class Patrol : IActivity
{
    public static readonly PluginSpec Spec = new("patrol", "task.patrol", "1.0.0", ["routeId", "rounds", "resume"]);
    public static bool Accepts(Job job) => !string.IsNullOrWhiteSpace(job.RouteId);
    private readonly GameSession _game;
    private readonly Route _route;
    private readonly GroundTravel _travel;
    private readonly string _stamp;
    private int _next;
    private int _skipped;
    private bool _targetSet;
    private bool _continuous;
    private WorldPoint? _hint;

    public string Label => _route.Name;
    public int Count => _route.Points.Length + (_route.Loop && _route.Points.Length > 1 ? 1 : 0);

    public Patrol(GameSession game, AtlasInfo atlas, Route route, RunJournal journal, bool resume)
    {
        _game = game;
        _route = route;
        _travel = new GroundTravel(game, atlas, route);
        _stamp = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { route, atlas.Id, atlas.Version, atlas.Revision }, JsonFile.Options)));
        if (resume && journal.ReadProgress(_stamp) is { Next: >= 0 } saved && saved.Next < Count)
        {
            _next = saved.Next;
            _skipped = saved.Skipped;
            _hint = saved.LastPosition;
        }
    }

    public void Reset()
    {
        _game.Reset();
        _travel.Reobserve();
        _continuous = false;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_game.Locator == null)
        {
            run.Log.Add("atlas.required");
            return StepResult.Unavailable;
        }
        int current = _next % _route.Points.Length;
        var point = _route.Points[current];
        if (!_targetSet)
        {
            run.Update(run.Live with { GoalIndex = _next, Target = point.Position,
                Prediction = null, Rejoin = null, Status = "patrol.target" });
            var previous = _next == 0 ? null : _route.Points[(_next - 1) % _route.Points.Length];
            if (!Route.GroundLeg(previous, point, _route.Points[0].Layer))
            {
                run.Log.Add("nav.gap");
                return Commit(run, false);
            }
            _travel.Target(point, _hint, _continuous, _route.CanContinueMoving(_next));
            _targetSet = true;
        }
        var arrival = await _travel.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (arrival == Arrival.Approaching) return StepResult.Continue;
        return Commit(run, arrival == Arrival.Confirmed);
    }

    private StepResult Commit(RunContext run, bool confirmed)
    {
        if (confirmed) _hint = run.Live.Pose;
        else _skipped++;
        _next++;
        _targetSet = false;
        _continuous = confirmed;
        run.Log.Add(confirmed ? "patrol.reached" : "patrol.skipped", _next.ToString());
        run.Update(run.Live with { GoalIndex = _next, Target = null, Prediction = null, Rejoin = null });
        run.Journal.SaveProgress(run.Id, _stamp, new(_next, _skipped, _hint));
        if (_next < Count) return StepResult.Continue;
        if (_skipped == Count) return StepResult.Unavailable;
        return _skipped > 0 ? StepResult.Partial : StepResult.Done;
    }

    public void Dispose() => _game.Dispose();
}
