namespace Apap.Core;

public sealed record FlowStep(string Id, int Count, int Repeats, int Gap, bool Skip, int Seconds, bool Confirm);
public sealed record FlowGroup(int Rounds, int Gap, FlowStep[] Steps);
public sealed record FlowProgress(Guid Id, string Plan, string Name, DateTimeOffset Started, int Total,
    string Step = "", int Round = 0, int Repeat = 0, int Done = 0, int Skipped = 0, int Left = 0, string Phase = "");

public sealed record Workflow(string Plan, string Name, string Clock, FlowGroup[] Groups, int Shutdown)
{
    public int Validate(int jobs)
    {
        if (string.IsNullOrWhiteSpace(Plan) || string.IsNullOrWhiteSpace(Name) ||
            Groups is not { Length: > 0 and <= 256 } || Shutdown != 0 && Shutdown is < 15 or > 300 ||
            Clock != "" && !TimeOnly.TryParseExact(Clock, "HH:mm", out _)) throw new DataError("error.queue");
        int count = 0, total = 0, steps = 0;
        foreach (var group in Groups)
        {
            if (group is not { Rounds: >= 1 and <= 999, Gap: >= 0 and <= 3600, Steps.Length: > 0 })
                throw new DataError("error.queue");
            foreach (var step in group.Steps)
            {
                if (++steps > 256 || step is not { Count: >= 0 and <= 256, Repeats: >= 1 and <= 99, Gap: >= 0 and <= 3600 }
                    || string.IsNullOrWhiteSpace(step.Id) || (step.Count == 0
                        ? step.Seconds is < 1 or > 86400 || step.Confirm : step.Seconds != 0))
                    throw new DataError("error.queue");
                count += step.Count;
                total += group.Rounds * step.Repeats;
            }
        }
        if (count != jobs || jobs > 256) throw new DataError("error.queue");
        return total + (Shutdown > 0 ? 1 : 0);
    }

    public DateTime NextStart(DateTime now)
    {
        if (Clock == "") return now;
        var target = now.Date + TimeOnly.ParseExact(Clock, "HH:mm").ToTimeSpan();
        return target <= now ? target.AddDays(1) : target;
    }

    // Revisit the same range of prepared jobs on each pass, without expanding large loops.
    public IEnumerable<(int Index, FlowStep Step, int Round, int Repeat, int Gap)> Passes()
    {
        int index = 0;
        foreach (var group in Groups)
        {
            int first = index;
            for (int round = 1; round <= group.Rounds; round++)
            {
                index = first;
                foreach (var step in group.Steps)
                {
                    for (int repeat = 1; repeat <= step.Repeats; repeat++)
                    {
                        bool end = ReferenceEquals(step, group.Steps[^1]) && repeat == step.Repeats && round < group.Rounds;
                        yield return (index, step, round, repeat, step.Gap + (end ? group.Gap : 0));
                    }
                    index += step.Count;
                }
            }
        }
    }
}

public sealed partial class Engine
{
    private FlowProgress? _flow;

    private async Task ExecuteWorkflow(Workflow workflow, Job[] jobs, Func<Job, IActivity> create, Action? shutdown,
        FlowProgress progress, CancellationToken token)
    {
        void Publish(FlowProgress next)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _flow = progress = next;
            }
        }

        async Task Wait(string phase, int seconds)
        {
            if (seconds <= 0) return;
            _log.Add(phase, seconds.ToString());
            long remaining = seconds * 1000L;
            while (remaining > 0)
            {
                while (Paused(token)) await Task.Delay(100, token);
                int left = (int)((remaining + 999) / 1000);
                if (left != progress.Left || progress.Phase != phase)
                    Publish(progress with { Phase = phase, Left = left });
                long before = Environment.TickCount64;
                await Task.Delay((int)Math.Min(remaining, 200), token);
                if (!Paused(token)) remaining -= Environment.TickCount64 - before;
            }
            Publish(progress with { Phase = "", Left = 0 });
        }

        var now = DateTime.Now;
        await Wait("wf.timer", (int)Math.Ceiling((workflow.NextStart(now) - now).TotalSeconds));
        foreach (var pass in workflow.Passes())
        {
            var step = pass.Step;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _index = step.Count > 0 ? pass.Index : jobs.Length;
                _run = null;
                _label = "";
                _count = 0;
                _round = 1;
                Publish(progress with { Step = step.Id, Round = pass.Round, Repeat = pass.Repeat,
                    Phase = step.Confirm ? "wf.review" : "" });
                if (step.Confirm) Pause();
            }
            while (Paused(token)) await Task.Delay(100, token);
            if (step.Confirm) Publish(progress with { Phase = "" });
            _log.Add("nav.workflow", $"{progress.Done + 1}/{progress.Total} · {pass.Round}/{pass.Repeat}");
            if (step.Count == 0) await Wait("task.wait", step.Seconds);
            else if (!await ExecuteQueue(jobs, token, create, pass.Index, step.Count))
            {
                if (!step.Skip) throw new DataError("task.failed");
                Publish(progress with { Skipped = progress.Skipped + 1 });
                _log.Add("wf.skipped");
            }
            Publish(progress with { Done = progress.Done + 1 });
            if (progress.Done < progress.Total) await Wait("wf.gap", pass.Gap);
        }

        if (workflow.Shutdown > 0)
        {
            if (progress.Skipped > 0 || shutdown == null) throw new DataError("wf.cancelledPower");
            await Wait("task.shutdown", workflow.Shutdown);
        }
        while (true)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_state == RunState.Running)
                {
                    if (workflow.Shutdown > 0)
                    {
                        shutdown!();
                        Publish(progress with { Done = progress.Total });
                    }
                    _state = RunState.Done;
                    _log.Add(progress.Skipped > 0 ? "task.partial" : "task.done");
                    return;
                }
            }
            await Task.Delay(100, token);
        }
    }
}
