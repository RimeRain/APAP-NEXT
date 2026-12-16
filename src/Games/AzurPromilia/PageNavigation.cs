using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum NavigationState { Waiting, Ready, Unavailable }

/// <summary>Records only the last hop taken. Each following hop is selected again from a fresh observation.</summary>
public sealed class PageNavigation(PageGraph pages, Settings settings)
{
    private readonly Dictionary<string, int> _misses = [];
    private readonly HashSet<string> _visited = [];
    private PageEdge? _last;
    private long _tryUntil;
    private int _ineffective;
    private bool _resetAttempted;
    public string? Goal { get; private set; }

    public void Reset()
    {
        _misses.Clear();
        _visited.Clear();
        _last = null;
        _ineffective = 0;
        _tryUntil = 0;
        _resetAttempted = false;
        Goal = null;
    }

    public NavigationState Go(GameSession game, Scene scene, string target, RunContext run)
    {
        if (Goal != target)
        {
            Reset();
            Goal = target;
        }
        if (scene.Page == target && scene.Overlay == null)
        {
            Reset();
            return NavigationState.Ready;
        }

        bool firstVisit = _visited.Add(scene.Page);
        if (_last != null)
        {
            if (scene.Page == _last.From)
            {
                if (run.NowMs < _tryUntil) return NavigationState.Waiting;
                _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
                run.Log.Add("nav.alternate", _last.Id);
            }
            else if (scene.Page != _last.To)
            {
                _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
            }
            else if (firstVisit) _ineffective = 0;
            else _misses[_last.Id] = _misses.GetValueOrDefault(_last.Id) + 1;
            _last = null;
        }

        bool Visible(PageEdge e) => e.Hit != null
            ? scene.Hits.ContainsKey(e.Hit)
            : e.Binding != null && settings.Bindings.ContainsKey(e.Binding);
        var path = pages.Path(scene.Page, target, Visible, _misses);
        if (path.Length == 0 || _ineffective >= 7)
        {
            if (!_resetAttempted && scene.Page != "ap.world")
            {
                _resetAttempted = true;
                _misses.Clear();
                _ineffective = 0;
                path = pages.Path(scene.Page, "ap.world", Visible);
            }
            if (path.Length == 0 || _ineffective >= 7)
            {
                run.Status("nav.unavailable");
                return NavigationState.Unavailable;
            }
        }
        _last = path[0];
        _ineffective++;
        int settleMs = scene.Page is "ap.map" or "ap.region" ? 850 : 250;
        _tryUntil = run.NowMs + settleMs + 1050;
        run.Status("nav.opening");
        if (_last.Hit != null) game.Click(run, scene, _last.Hit, settleMs);
        else game.Key(run, scene, _last.Binding!, settleMs);
        return NavigationState.Waiting;
    }
}
