using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Farm;

namespace Apap.Plugins.ShinyFarm;

/// <summary>
/// The farm task: the farm lines checked on the farm page for one map, run one after another. A round
/// is over when its last line is. The task loops on its own when the job names more than one round:
/// the first line that had something to do is where the interval before the next round counts from.
/// Zero rounds loops without an end.
/// A line that gives up is named in the log and the batch goes on with the next one: the batch is
/// partial when another line ran, and unavailable when no line left its start.
/// </summary>
public sealed class FarmBatch(IReadOnlyList<Route> lines, Func<GameSession> session, RunJournal journal, FarmShots shots,
    Action<WorldPoint>? onCleared = null) : IActivity
{
    public const string Id = "farm_shiny";
    public static readonly PluginSpec Spec = new(Id, "task.farm_shiny", "1.0.0", ["lines", "rounds", "intervalSec", "resume"]);

    /// <summary>A farm task names the lines it runs. They are resolved and checked before the task starts.</summary>
    public static bool Accepts(Job job) => job.Lines is { Length: > 0 and <= 256 } named &&
        named.Distinct(StringComparer.Ordinal).Count() == named.Length && named.All(id => !string.IsNullOrWhiteSpace(id));

    // Lines held for a found special kibo are left out. Their engines are never built.
    private readonly IReadOnlySet<string> _held = journal.OpenLines(Id);
    private long? _finishedFrame;
    private FarmLine? _line;
    private int _index = -1, _goals, _finished;
    private bool _gaveUp, _worked;

    public string Label => lines.Count <= 3 ? string.Join(" · ", lines.Select(line => line.Name))
        : string.Join(" · ", lines.Take(2).Select(line => line.Name)) + " · +" + (lines.Count - 2);
    public string MapId => lines[0].MapId;
    // A line handles its own blocked points, so a batch is never started over as a whole.
    public int RetryLimit => 0;
    /// <summary>Goals of the lines that are not held. A round in which every line is held has nothing to do.</summary>
    public int Count => lines.Where(line => !_held.Contains(line.Id)).Sum(line => Math.Max(0, line.Points.Length - 1));

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        var line = _line;
        if (line == null)
        {
            int next = _index + 1;
            while (next < lines.Count && _held.Contains(lines[next].Id))
            {
                run.Log.Add("farmShiny.avoided", lines[next].Name);
                next++;
            }
            if (next >= lines.Count)
                return _gaveUp ? _worked ? StepResult.Partial : StepResult.Unavailable : StepResult.Done;
            if (_finishedFrame is { } previous && (frame == null || frame.Sequence == previous))
                return StepResult.Continue;
            _index = next;
            // Each line counts its goals from where the lines before it stopped.
            _goals += _finished;
            run.Update(new(GoalIndex: _goals, ActiveLine: lines[next].Id));
            line = _line = new FarmLine(lines[next], session(), journal, shots, onCleared, _goals);
        }
        var result = await line.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
        if (result is StepResult.Continue or StepResult.Review) return result;
        _finishedFrame = frame?.Sequence;
        // A line that gave up counts the goals it dealt with, not the ones it never flew to.
        _finished = result == StepResult.Done && !line.FindSaved ? line.Count : line.Reached;
        // A line that had goals ran. The first of them starts the interval before the next round.
        if (line.Departed) run.PartEnded();
        // A line that gave up leaves the batch partial when another line ran, and unavailable when none did.
        _gaveUp |= result != StepResult.Done;
        _worked |= line.Count > 0 && (result == StepResult.Done || line.Departed);
        line.Dispose();
        _line = null;
        return StepResult.Continue;
    }

    public void Reset(long releasedAt)
    {
        _line?.Reset(releasedAt);
    }

    public void Dispose()
    {
        _line?.Dispose();
        _line = null;
    }
}
