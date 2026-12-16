using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace APAPNext.Games.AzurPromilia.Combat;

public sealed record CombatRotation(string Id, string Name, int ReLockIntervalMs, IReadOnlyList<CombatRotation.Step> Steps)
{
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
    [JsonDerivedType(typeof(Switch), "Switch")]
    [JsonDerivedType(typeof(Skill), "Skill")]
    [JsonDerivedType(typeof(Attack), "Attack")]
    [JsonDerivedType(typeof(HeavyAttack), "HeavyAttack")]
    [JsonDerivedType(typeof(Dodge), "Dodge")]
    [JsonDerivedType(typeof(Wait), "Wait")]
    [JsonDerivedType(typeof(ReLock), "ReLock")]
    public abstract record Step
    {
        public int PostDelayMs { get; init; }
    }

    public sealed record Switch(int Slot) : Step;
    public sealed record Skill(string Key) : Step;
    public sealed record Attack(int Count, int IntervalMs) : Step;
    public sealed record HeavyAttack(int HoldMs) : Step;
    public sealed record Dodge : Step;
    public sealed record Wait(int Ms) : Step;
    public sealed record ReLock(string Button = "MiddleClick") : Step;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowOutOfOrderMetadataProperties = true,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static CombatRotation Parse(string json)
    {
        var rotation = JsonSerializer.Deserialize<CombatRotation>(json, Json) ?? throw new JsonException();
        rotation.Validate();
        return rotation;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Name) || ReLockIntervalMs < 0 || Steps is not { Count: > 0 })
            throw new JsonException("Invalid rotation header or empty steps");
        for (int i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (step is not (Switch { Slot: >= 1 and <= 3 } or Skill { Key: "Q" or "E" or "R" }
                or Attack { Count: > 0, IntervalMs: > 0 } or HeavyAttack { HoldMs: > 0 }
                or Dodge or Wait { Ms: > 0 } or ReLock { Button: "MiddleClick" }) || step.PostDelayMs < 0)
                throw new JsonException($"Invalid steps[{i}]");
        }
    }

    // One executor per combat. Dispatch owns press/release (including cancellation); Wait stays local.
    public async Task RunAsync(Func<Step, CancellationToken, Task> dispatch, CancellationToken token)
    {
        Validate();
        var clock = Stopwatch.StartNew();
        long lastLock = 0; // Initial lock belongs to target acquisition. Zero interval disables periodic clicks.
        async Task Send(Step action)
        {
            token.ThrowIfCancellationRequested();
            await dispatch(action, token).ConfigureAwait(false);
            if (action is ReLock) lastLock = clock.ElapsedMilliseconds;
        }

        async Task Delay(int ms)
        {
            long end = clock.ElapsedMilliseconds + ms;
            while (true)
            {
                long now = clock.ElapsedMilliseconds;
                long due = ReLockIntervalMs == 0 ? long.MaxValue : lastLock + ReLockIntervalMs;
                if (now >= end) return;
                if (now >= due) await Send(new ReLock()).ConfigureAwait(false);
                else await Task.Delay((int)(Math.Min(end, due) - now), token).ConfigureAwait(false);
            }
        }

        while (true)
        {
            long started = clock.ElapsedMilliseconds;
            foreach (var step in Steps)
            {
                token.ThrowIfCancellationRequested();
                int count = step is Attack attack ? attack.Count : 1;
                for (int i = 0; i < count; i++)
                {
                    if (step is not ReLock && ReLockIntervalMs > 0 && clock.ElapsedMilliseconds - lastLock >= ReLockIntervalMs)
                        await Send(new ReLock()).ConfigureAwait(false);
                    if (step is Wait wait) await Delay(wait.Ms).ConfigureAwait(false);
                    else if (step is Attack hit)
                    {
                        await Send(new Attack(1, hit.IntervalMs)).ConfigureAwait(false);
                        if (i + 1 < count) await Delay(hit.IntervalMs).ConfigureAwait(false);
                    }
                    else await Send(step).ConfigureAwait(false);
                }
                await Delay(step.PostDelayMs).ConfigureAwait(false);
            }
            // Even a zero-delay rotation with synchronous dispatch must yield to cancellation.
            if (clock.ElapsedMilliseconds == started) await Task.Delay(1, token).ConfigureAwait(false);
        }
    }
}
