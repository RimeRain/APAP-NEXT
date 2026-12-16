using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private sealed class ProbeActivity(Job job, Func<StepResult> next) : IActivity
    {
        public string Label => job.RouteId;
        public int Count => 1;
        public int RetryLimit => 2;
        public void Reset() { }
        public void Dispose() { }
        public ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
            => ValueTask.FromResult(next());
    }

    private static async Task QueueRecovery()
    {
        var dir = Directory.CreateTempSubdirectory("next-queue-");
        try
        {
            var log = new RecentLog();
            await using var journal = new RunJournal(dir.FullName, log);
            var attempts = new List<string>();
            await using var engine = new Engine(journal, log, () => null, _ => { }, _ => { }, (_, _) => { });
            engine.Start([new("patrol", "a", Resume: true), new("patrol", "b", 2, true), new("patrol", "c")],
                job => new ProbeActivity(job, () =>
                {
                    attempts.Add(job.RouteId + (job.Resume ? "+" : ""));
                    if (job.RouteId == "a") return StepResult.Unavailable;
                    return job.RouteId == "b" && attempts.Count == 4 ? StepResult.Unavailable : StepResult.Done;
                }));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (engine.Active) await Task.Delay(10, timeout.Token);
            Check(attempts.SequenceEqual(["a+", "a", "a", "b+", "b", "b", "c"]),
                "retry from start, independent budgets, exhausted route skipped, next rounds preserved");
            Check(engine.View().State == RunState.Done && engine.View().Live.Status == "task.partial",
                "one exhausted route does not stop the batch");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(true);
        }
    }
}
