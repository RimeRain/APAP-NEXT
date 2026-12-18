using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Home;

public sealed class Harvest(GameSession game) : IActivity
{
    public static readonly PluginSpec Spec = new("harvest", "task.harvest", "1.0.0", ["rounds"]);
    public static bool Accepts(Job job) => string.IsNullOrEmpty(job.RouteId) && !job.Resume && !job.Loop;
    public string Label => "ap.harvest";
    public int Count => 2;
    private int _completed, _escapes;
    private bool _returning;
    private long _deadline, _readyAt, _sentFrame = -1;

    public void Reset()
    {
        game.Reset();
        _deadline = 0;
        _sentFrame = -1;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_deadline == 0) _deadline = run.NowMs + 60000;
        if (run.NowMs > _deadline) return Fail(run, "harvest.timeout");
        if (run.NowMs < _readyAt) return StepResult.Continue;
        var scene = await game.ObserveAsync(frame, run, cancel, homeTarget: "ap.home", returningFromHarvest: _returning)
            .ConfigureAwait(false);
        if (frame == null || scene == null || scene.FrameId == _sentFrame) return StepResult.Continue;
        cancel.ThrowIfCancellationRequested();
        if (!_returning)
        {
            var state = game.Navigation.Go(game, scene, "ap.home", run);
            if (state == NavigationState.Unavailable) return Fail(run, "nav.unavailable");
            if (state != NavigationState.Ready) return StepResult.Continue;
            bool ranch = _completed == 1;
            var point = HomeHarvest.Basket(frame.Content, ranch);
            if (!frame.Content.Contains(point)) return Fail(run, "nav.unavailable");
            int settle = ranch ? 850 : 2000;
            game.Act(run, scene, new(InputKind.Click, From: point), settle);
            _returning = true;
            _sentFrame = scene.FrameId;
            _readyAt = run.NowMs + settle;
            _escapes = 0;
            _deadline = run.NowMs + 30000;
            run.Status(ranch ? "harvest.ranch" : "harvest.building");
            return StepResult.Continue;
        }

        var action = HomeHarvest.ReturnStep(scene.Page, scene.Overlay, _escapes);
        if (action == HomeHarvest.ReturnAction.Arrived)
        {
            _returning = false;
            _deadline = 0;
            _completed++;
            run.Update(run.Live with { GoalIndex = _completed, Status = "harvest.menu" });
            return _completed == Count ? StepResult.Done : StepResult.Continue;
        }
        if (action == HomeHarvest.ReturnAction.Stop) return Fail(run, "harvest.timeout");
        game.Key(run, scene, "menu", 1000);
        _escapes++;
        _sentFrame = scene.FrameId;
        run.Status("harvest.back");
        return StepResult.Continue;
    }

    private StepResult Fail(RunContext run, string key)
    {
        run.Fail(key);
        return _completed > 0 || _returning ? StepResult.Partial : StepResult.Unavailable;
    }

    public void Dispose() => game.Dispose();
}
