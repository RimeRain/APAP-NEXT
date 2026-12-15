using System;
using System.Collections.Generic;

namespace ApapNext.Games.AzurPromilia;

public enum DiscoveryKind
{
    SpecialKibo,
    KiboEgg
}

public enum DiscoveryStatus
{
    Candidate,
    Confirmed
}

public sealed record FrameSighting(
    long FrameSequence,
    DiscoveryKind Kind,
    double PlayerWorldX,
    double PlayerWorldZ,
    double BearingDegClockwiseNorth,
    double DistanceMeters,
    double Confidence,
    string SourceTag);

public sealed record DiscoveryRecord(
    string Id,
    DiscoveryKind Kind,
    double WorldX,
    double WorldZ,
    int ObservationCount,
    double MaxConfidence,
    DiscoveryStatus Status,
    string SourceTag);

/// <summary>
/// Same-frame bearing/range world projection, spatial deduplication, and monotonic confirmation tracker
/// for Special Kibo and Kibo Egg sightings.
/// </summary>
public sealed class KiboDiscoveryTracker
{
    private readonly double _mergeRadiusMeters;
    private readonly int _confirmThreshold;
    private readonly List<DiscoveryRecord> _records = new();
    private int _nextId = 1;

    public IReadOnlyList<DiscoveryRecord> Records => _records;

    public KiboDiscoveryTracker(double mergeRadiusMeters = 12.0, int confirmThreshold = 2)
    {
        _mergeRadiusMeters = Math.Max(1.0, mergeRadiusMeters);
        _confirmThreshold = Math.Max(1, confirmThreshold);
    }

    /// <summary>
    /// Converts player world position + clockwise-from-north bearing (degrees) + distance (meters)
    /// into target world coordinates (X east, Z north).
    /// </summary>
    public static (double WorldX, double WorldZ) ProjectSighting(
        double playerX,
        double playerZ,
        double bearingDegClockwiseNorth,
        double distanceMeters)
    {
        var rad = bearingDegClockwiseNorth * (Math.PI / 180.0);
        var dist = Math.Max(0.0, distanceMeters);
        return (playerX + Math.Sin(rad) * dist, playerZ + Math.Cos(rad) * dist);
    }

    public DiscoveryRecord RecordSighting(FrameSighting sighting)
    {
        var (tx, tz) = ProjectSighting(
            sighting.PlayerWorldX,
            sighting.PlayerWorldZ,
            sighting.BearingDegClockwiseNorth,
            sighting.DistanceMeters);

        var matchIdx = -1;
        var bestDist = double.MaxValue;
        for (var i = 0; i < _records.Count; i++)
        {
            var r = _records[i];
            if (r.Kind != sighting.Kind)
                continue;
            var d = double.Hypot(r.WorldX - tx, r.WorldZ - tz);
            if (d <= _mergeRadiusMeters && d < bestDist)
            {
                bestDist = d;
                matchIdx = i;
            }
        }

        if (matchIdx >= 0)
        {
            var existing = _records[matchIdx];
            var count = existing.ObservationCount + 1;
            var mergedX = (existing.WorldX * existing.ObservationCount + tx) / count;
            var mergedZ = (existing.WorldZ * existing.ObservationCount + tz) / count;
            var maxConf = Math.Max(existing.MaxConfidence, sighting.Confidence);
            // Monotonic confirmation: once Confirmed, never downgrade
            var status = existing.Status == DiscoveryStatus.Confirmed || count >= _confirmThreshold
                ? DiscoveryStatus.Confirmed
                : DiscoveryStatus.Candidate;

            var updated = existing with
            {
                WorldX = mergedX,
                WorldZ = mergedZ,
                ObservationCount = count,
                MaxConfidence = maxConf,
                Status = status
            };
            _records[matchIdx] = updated;
            return updated;
        }

        var initialStatus = _confirmThreshold <= 1 ? DiscoveryStatus.Confirmed : DiscoveryStatus.Candidate;
        var created = new DiscoveryRecord(
            Id: $"disc_{_nextId++}",
            Kind: sighting.Kind,
            WorldX: tx,
            WorldZ: tz,
            ObservationCount: 1,
            MaxConfidence: sighting.Confidence,
            Status: initialStatus,
            SourceTag: sighting.SourceTag);
        _records.Add(created);
        return created;
    }

    public bool TryConfirm(string recordId)
    {
        for (var i = 0; i < _records.Count; i++)
        {
            if (string.Equals(_records[i].Id, recordId, StringComparison.Ordinal))
            {
                _records[i] = _records[i] with { Status = DiscoveryStatus.Confirmed };
                return true;
            }
        }
        return false;
    }
}
