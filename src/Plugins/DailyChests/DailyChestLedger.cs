using System.Text.Json;
using Apap.Core;

namespace Apap.Plugins.DailyChests;

public sealed record DailyChestLedgerConfig(int MinSingleYuni = 200, double ResetUtcOffsetHours = 8.0, int ResetHour = 4)
{
    public void Validate()
    {
        if (MinSingleYuni <= 0)
            throw new DataError("dailyChests.invalidLedgerConfig");
        if (!double.IsFinite(ResetUtcOffsetHours) || ResetUtcOffsetHours is < -12.0 or > 14.0)
            throw new DataError("dailyChests.invalidLedgerConfig");
        if (ResetHour is < 0 or > 23)
            throw new DataError("dailyChests.invalidLedgerConfig");
    }
}

public sealed record ChestLedgerEntry(
    string ChestId,
    ChestOutcomeStatus Status,
    RecoveryHint Recovery,
    int Attempts,
    double ElapsedSeconds,
    bool MimicTriggered,
    RewardEvidence Reward,
    string Reason,
    DateTimeOffset RecordedAtUtc);

public sealed record DailyChestLedgerSnapshot(
    int SchemaVersion,
    DateOnly CycleDate,
    DailyChestLedgerConfig Config,
    ChestLedgerEntry[] Entries);

public sealed class DailyChestLedger : IDailyChestLedger
{
    private const int CurrentSchemaVersion = 1;

    private readonly Lock _gate = new();
    private readonly Dictionary<DateOnly, Dictionary<string, ChestLedgerEntry>> _byCycle = new();

    public DailyChestLedgerConfig Config { get; }

    public DailyChestLedger(DailyChestLedgerConfig? config = null)
    {
        Config = config ?? new DailyChestLedgerConfig();
        Config.Validate();
    }

    public DateOnly ResolveCycleDate(DateTimeOffset utcNow)
    {
        var shifted = utcNow.ToOffset(TimeSpan.FromHours(Config.ResetUtcOffsetHours));
        var adjusted = shifted - TimeSpan.FromHours(Config.ResetHour);
        return DateOnly.FromDateTime(adjusted.DateTime);
    }

    public bool IsCompletedForCycle(string chestId, DateOnly cycleDate)
    {
        if (string.IsNullOrWhiteSpace(chestId)) return false;

        lock (_gate)
        {
            return _byCycle.TryGetValue(cycleDate, out var map) &&
                map.TryGetValue(chestId, out var entry) &&
                IsCompletedStatus(entry.Status);
        }
    }

    public void RecordOutcome(string chestId, DateOnly cycleDate, ChestOutcome outcome, DateTimeOffset recordedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(chestId))
            throw new DataError("dailyChests.invalidChestId");
        if (outcome is null)
            throw new DataError("dailyChests.invalidOutcome");

        outcome.Validate();

        if (outcome.IsCollected)
        {
            var rewardCheck = outcome.Reward ?? new RewardEvidence();
            if (!rewardCheck.MeetsThreshold(Config.MinSingleYuni))
                throw new DataError("dailyChests.rewardBelowThreshold");
        }

        lock (_gate)
        {
            if (!_byCycle.TryGetValue(cycleDate, out var map))
            {
                map = new Dictionary<string, ChestLedgerEntry>(StringComparer.Ordinal);
                _byCycle[cycleDate] = map;
            }

            map.TryGetValue(chestId, out var existing);
            int attempts = (existing?.Attempts ?? 0) + 1;

            if (existing is not null && IsCollectedStatus(existing.Status) && !outcome.IsCollected)
            {
                map[chestId] = existing with { Attempts = attempts, RecordedAtUtc = recordedAtUtc };
                return;
            }

            var reward = outcome.Reward ?? new RewardEvidence();
            map[chestId] = new ChestLedgerEntry(
                chestId,
                outcome.Status,
                outcome.Recovery,
                attempts,
                outcome.ElapsedSeconds,
                outcome.MimicTriggered,
                reward,
                outcome.Reason ?? string.Empty,
                recordedAtUtc);
        }
    }

    public IReadOnlyCollection<string> CompletedChestIds(DateOnly cycleDate)
    {
        lock (_gate)
        {
            if (!_byCycle.TryGetValue(cycleDate, out var map))
                return Array.Empty<string>();

            var result = new List<string>();
            foreach (var kv in map)
            {
                if (IsCompletedStatus(kv.Value.Status))
                    result.Add(kv.Key);
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }

    public ChestLedgerEntry? GetEntry(string chestId, DateOnly cycleDate)
    {
        if (string.IsNullOrWhiteSpace(chestId)) return null;

        lock (_gate)
        {
            return _byCycle.TryGetValue(cycleDate, out var map) && map.TryGetValue(chestId, out var entry)
                ? entry
                : null;
        }
    }

    public void ClearCycle(DateOnly cycleDate)
    {
        lock (_gate) _byCycle.Remove(cycleDate);
    }

    public string ExportJson(DateOnly cycleDate)
    {
        ChestLedgerEntry[] entries;
        lock (_gate)
        {
            if (_byCycle.TryGetValue(cycleDate, out var map))
            {
                var list = new List<ChestLedgerEntry>(map.Values);
                list.Sort((a, b) => string.CompareOrdinal(a.ChestId, b.ChestId));
                entries = list.ToArray();
            }
            else
            {
                entries = Array.Empty<ChestLedgerEntry>();
            }
        }

        var snapshot = new DailyChestLedgerSnapshot(CurrentSchemaVersion, cycleDate, Config, entries);
        return JsonSerializer.Serialize(snapshot);
    }

    public void ImportJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new DataError("dailyChests.corruptLedger");

        DailyChestLedgerSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<DailyChestLedgerSnapshot>(json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new DataError("dailyChests.corruptLedger");
        }

        if (snapshot is null || snapshot.SchemaVersion != CurrentSchemaVersion || snapshot.Config is null || snapshot.Entries is null)
            throw new DataError("dailyChests.corruptLedger");

        try
        {
            snapshot.Config.Validate();
        }
        catch (DataError)
        {
            throw new DataError("dailyChests.corruptLedger");
        }

        foreach (var entry in snapshot.Entries)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.ChestId) ||
                entry.Reward is null ||
                entry.Attempts <= 0 ||
                !double.IsFinite(entry.ElapsedSeconds) ||
                entry.ElapsedSeconds < 0 ||
                (IsCollectedStatus(entry.Status) && !entry.Reward.MeetsThreshold(Config.MinSingleYuni)))
            {
                throw new DataError("dailyChests.corruptLedger");
            }
        }

        lock (_gate)
        {
            if (!_byCycle.TryGetValue(snapshot.CycleDate, out var map))
            {
                map = new Dictionary<string, ChestLedgerEntry>(StringComparer.Ordinal);
                _byCycle[snapshot.CycleDate] = map;
            }

            foreach (var entry in snapshot.Entries)
            {
                map[entry.ChestId] = map.TryGetValue(entry.ChestId, out var existing)
                    ? MergeEntries(existing, entry)
                    : entry;
            }
        }
    }

    private static bool IsCompletedStatus(ChestOutcomeStatus status) =>
        status is ChestOutcomeStatus.Empty or ChestOutcomeStatus.CollectedNormal or ChestOutcomeStatus.CollectedMimic;

    private static bool IsCollectedStatus(ChestOutcomeStatus status) =>
        status is ChestOutcomeStatus.CollectedNormal or ChestOutcomeStatus.CollectedMimic;

    private static ChestLedgerEntry MergeEntries(ChestLedgerEntry existing, ChestLedgerEntry incoming)
    {
        int attempts = Math.Max(existing.Attempts, incoming.Attempts);
        bool existingCollected = IsCollectedStatus(existing.Status);
        bool incomingCollected = IsCollectedStatus(incoming.Status);

        if (existingCollected && !incomingCollected)
            return existing with { Attempts = attempts };
        if (!existingCollected && incomingCollected)
            return incoming with { Attempts = attempts };

        var chosen = incoming.RecordedAtUtc >= existing.RecordedAtUtc ? incoming : existing;
        return chosen with { Attempts = attempts };
    }
}
