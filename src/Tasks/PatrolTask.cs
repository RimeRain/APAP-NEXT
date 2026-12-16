using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;

namespace APAPNext.Tasks;

// One cursor per run. Pose, classifier hits and combat evidence belong to the same capture.
public sealed class PatrolTask
{
    public sealed record Observation(long AtMs, string MapId, RoutePoint? Position, FlightPosture Posture,
        double? CameraDeg = null, int? Cruise = null, long ConfirmedHoldMs = 0, bool Interrupted = false,
        bool Obscured = false, string? LandedAt = null, string? CapturedPoint = null,
        bool Reticle = false, bool CombatUi = false, IReadOnlyList<Discovery>? Discoveries = null,
        (MapAnchor First, MapAnchor Second)? MapArrival = null,
        bool Native = false, double Sigma = 0, TerrainMotion.Velocity? Velocity = null,
        bool Forward = false, double? Height = null, double Satiety = 1);
    public enum ActionKind { Wait, Execute, Recover, Fight, Review, Finished, Coast, Brake }
    public sealed record Command(ActionKind Kind, RouteStep? Step = null, double TurnDeg = 0,
        long HoldMs = 0, RecoveryStage? Recovery = null);

    private readonly RouteSchema route;
    private readonly FlightSpeedRef speed;
    private readonly PatrolMap? terrain;
    public int ReferenceSpeed => speed.ObservedCruise;
    private readonly CombatRotation? rotation;
    private readonly int lookahead;
    private readonly bool loop;
    private RouteCursor cursor;
    private LockOnReticleDetector.ExitCheck? combat;
    private const int StallMs = 1500;
    private int anchoredIndex = -1;
    private bool holding, issued, reviewSent, lostFix;
    private ArrivalEvidence arrival = new();
    private readonly FlightCorridor corridor = new();
    private long turningSince = -1;
    private double bestTurn;
    private long groundedSince = -1;
    public bool InCombat => combat != null;
    private long lastAt = -1, progressAt;
    private double bestDistance = double.PositiveInfinity;
    public int Index => cursor.Index;
    public bool AfterTakeoff => Index > 0 && route.Steps[Index - 1] is Takeoff;
    public int Stalls => cursor.Stalls;
    public long RemainingDurationMs => cursor.RemainingDurationMs;
    public long RelativeHoldMs => cursor.RelativeHoldMs;

    public PatrolTask(RouteSchema route, FlightSpeedRef speed, CombatRotation? rotation = null,
        int lookahead = 3, bool loop = false, PatrolMap? terrain = null)
    {
        TaskCatalog.Validate(loop ? "shiny" : "patrol", route, speed, rotation);
        this.terrain = terrain;
        this.route = route;
        this.speed = speed;
        this.rotation = rotation;
        this.lookahead = lookahead;
        this.loop = loop;
        cursor = new(route, route.MapId, lookahead);
    }

    public static IEnumerable<Discovery> UniqueHits(IEnumerable<Discovery> hits) => hits
        .Where(d => d.Kind is "egg" or "special_kibo" && !string.IsNullOrWhiteSpace(d.FrameId)
            && double.IsFinite(d.X) && double.IsFinite(d.Y))
        .DistinctBy(d => (d.FrameId, d.MapId, d.Kind, d.X, d.Y));

    // Blend toward the outgoing leg only within the approach corridor. Arrival still
    // uses the authored centre and radius and never crosses an action boundary.
    public static double ApproachBearing(RoutePoint position, Movement current, RouteStep? next)
    {
        double dx = current.X - position.X, dy = current.Y - position.Y;
        double direct = Math.Atan2(dx, dy) * 180 / Math.PI;
        if (current is not FlyWaypoint || next is not FlyWaypoint exit) return direct;
        double distance = double.Hypot(dx, dy), r = current.ArrivalRadius;
        double ex = exit.X - current.X, ey = exit.Y - current.Y, length = double.Hypot(ex, ey);
        if (distance >= 3 * r || length < 2 * r || distance <= r ||
            Math.Abs(CameraCourse.Delta(Math.Atan2(ex, ey) * 180 / Math.PI, direct)) > 105) return direct;
        double lead = .5 * r * (3 * r - distance) / (2 * r);
        return Math.Atan2(dx + lead * ex / length, dy + lead * ey / length) * 180 / Math.PI;
    }

    private void ResetAttempt()
    {
        corridor.Reset();
        issued = holding = lostFix = false;
        turningSince = -1;
        progressAt = lastAt;
        bestDistance = double.PositiveInfinity;
    }

    private Command Complete()
    {
        cursor.ConfirmCurrent();
        arrival = new();
        ResetAttempt();
        return new(ActionKind.Wait);
    }

    public bool HasReanchored => anchoredIndex == Index;

    public void ResetPositionEvidence()
    {
        if (cursor.Current is not Movement) return;
        arrival = new();
        ResetAttempt();
    }

    public void ConfirmReanchor()
    {
        if (cursor.Current is not Movement || Stalls < 5) throw new InvalidOperationException();
        anchoredIndex = Index;
        arrival = new();
        ResetAttempt();
    }

    public bool TryAbandonBlockedPoint()
    {
        if (!HasReanchored || lookahead < 1 || !cursor.AbandonToAdjacent()) return false;
        arrival = new();
        ResetAttempt();
        return true;
    }

    private Command Recover(bool localized = true)
    {
        var step = cursor.Current;
        arrival.Interrupt();
        turningSince = -1;
        var stage = localized ? cursor.ReportStall() : RecoveryStage.Recheck;
        if (!localized) lostFix = true;
        progressAt = lastAt;
        holding = false;
        if (stage == RecoveryStage.Reanchor) issued = false;
        return new(ActionKind.Recover, step, Recovery: stage);
    }

    private Command Combat(Observation o)
    {
        ResetAttempt();
        arrival.Interrupt();
        groundedSince = -1;
        combat ??= new();
        if (o.Obscured || o.Interrupted)
        {
            combat = new();
            reviewSent = false;
            return new(ActionKind.Wait);
        }
        if (reviewSent)
        {
            // First fresh observation after the review provides a conservative time bound.
            combat.ConfirmReviewInput(o.AtMs);
            reviewSent = false;
        }
        switch (combat.Observe(o.AtMs, o.Reticle, o.CombatUi))
        {
            case LockDecision.Fighting: return new(ActionKind.Fight);
            case LockDecision.AdjustViewAndMiddleClick:
                reviewSent = true;
                return new(ActionKind.Review);
            case LockDecision.Ended: combat = null; break;
        }
        return new(ActionKind.Wait);
    }

    // AtMs is monotonic capture time. ConfirmedHoldMs is only the visually verified portion
    // of the preceding hold interval, never wall time spent waiting for a new fix.
    public Command Next(Observation o)
    {
        if (o.AtMs <= lastAt) return new(ActionKind.Wait);
        lastAt = o.AtMs;
        if (rotation == null && (o.Reticle || o.CombatUi)) o = o with { Reticle = false, CombatUi = false };
        if (!o.Forward || !o.Native || o.Interrupted || o.Obscured || o.Reticle || o.CombatUi ||
            o.MapId != route.MapId || o.Posture != FlightPosture.Airborne) corridor.Reset();
        if (rotation != null && (combat != null || o.Reticle || o.CombatUi)) return Combat(o);
        if (cursor.Current == null)
        {
            if (!loop) return new(ActionKind.Finished);
            anchoredIndex = -1;
            cursor = new(route, route.MapId, lookahead);
            ResetAttempt();
        }
        var step = cursor.Current!;
        bool wasHolding = holding;
        holding = false;
        if (o.Obscured || o.Interrupted || o.MapId != route.MapId || o.Reticle || o.CombatUi)
        {
            arrival.Interrupt();
            groundedSince = turningSince = -1;
            return new(ActionKind.Wait);
        }
        if (step is FlyWaypoint or VerticalHold && o.Posture is FlightPosture.Ground or FlightPosture.MountedGround)
        {
            arrival.Interrupt();
            if (groundedSince < 0) groundedSince = lastAt;
            if (lastAt - groundedSince < 150) return new(ActionKind.Wait);
            groundedSince = lastAt + StallMs;
            return new(ActionKind.Execute, new Takeoff());
        }
        groundedSince = -1;
        if (o.MapArrival is { } pair)
        {
            return step is FlyWaypoint goal && o.Posture == FlightPosture.Airborne &&
                pair.First.MapId == route.MapId && pair.First.Confirms(pair.Second, goal)
                ? Complete() : new(ActionKind.Wait);
        }
        switch (step)
        {
            case Teleport tp:
                if (issued && o.LandedAt == tp.TpId && o.Position is { } landing &&
                    (o.Posture is FlightPosture.Ground or FlightPosture.MountedGround ||
                     o.Posture == FlightPosture.Airborne && route.Steps.ElementAtOrDefault(Index + 1) is Takeoff))
                {
                    double offset = double.Hypot(landing.X - tp.LandingPos.X, landing.Y - tp.LandingPos.Y);
                    if (offset > 16) { arrival.Interrupt(); return new(ActionKind.Wait); }
                    if (arrival.Observe(lastAt, landing, offset, 16) == ApproachState.Arrived) return Complete();
                    return new(ActionKind.Wait);
                }
                arrival.Interrupt();
                // A slow loading screen or an uncertain landing must never trigger another click.
                if (issued) return new(ActionKind.Wait);
                break;
            case Takeoff:
                if (o.Posture == FlightPosture.Airborne) return Complete();
                if (o.Posture == FlightPosture.Unknown) return Recover(false);
                break;
            case ObserveSnapshot snapshot:
                if (issued && o.CapturedPoint == snapshot.PointId) return Complete();
                break;
            case VerticalHold:
                if (o.Posture != FlightPosture.Airborne) return Recover(false);
                if (RemainingDurationMs == 0)
                {
                    // At takeoff the HUD reports horizontal velocity (often zero in hover).
                    // A valid measured cruise wins. Preserve authored time for a stationary departure.
                    int? cruise = o.Cruise;
                    if ((cruise is null or 0) && AfterTakeoff)
                        cruise = speed.ObservedCruise;
                    if (cruise is not (>= 300 and <= 2500)) return Recover(false);
                    int effective = (int)Math.Round(cruise.Value * (o.Satiety is .5 or .8 ? o.Satiety : 1));
                    cursor.BeginHold(speed, Math.Clamp(effective, 300, 2500));
                }
                else if (wasHolding && o.ConfirmedHoldMs > 0)
                {
                    cursor.TickHold(o.ConfirmedHoldMs, o.Posture, true, o.Obscured, o.Interrupted);
                    progressAt = lastAt;
                    if (RemainingDurationMs == 0)
                    {
                        ResetAttempt();
                        return new(ActionKind.Wait);
                    }
                }
                else if (wasHolding && lastAt - progressAt >= StallMs) return Recover();
                if (!wasHolding) progressAt = lastAt;
                holding = true;
                return new(ActionKind.Execute, step, HoldMs: RemainingDurationMs);
            case Movement move:
                if (o.Position is not { } pos || !double.IsFinite(pos.X) || !double.IsFinite(pos.Y)
                    || o.Posture == FlightPosture.Unknown || (move is FlyWaypoint) != (o.Posture == FlightPosture.Airborne))
                    return Recover(localized: false);
                double dx = move.X - pos.X, dy = move.Y - pos.Y;
                double distance = double.Hypot(dx, dy);
                double direct = Math.Atan2(dx, dy) * 180 / Math.PI;
                var priorLeg = Index > 0 ? route.Steps[Index - 1] as FlyWaypoint : null;
                var nextLeg = route.Steps.ElementAtOrDefault(Index + 1) as FlyWaypoint;
                double mps = o.Velocity is { Mps: >= 2 and <= 18 } v && lastAt / 1000d - v.Time is >= -.002 and <= .6
                    ? v.Mps : ReferenceSpeed / 100d * o.Satiety;
                bool blend = terrain != null && priorLeg != null && move is FlyWaypoint at && nextLeg != null &&
                    FlightCorridor.CanCoast(priorLeg, at, nextLeg, mps * terrain.Units);
                bool ordered = terrain != null && o.Forward && o.Native && move is FlyWaypoint flight && Index > 0 &&
                    route.Steps[Index - 1] is FlyWaypoint incoming && route.Steps.ElementAtOrDefault(Index + 1) is FlyWaypoint &&
                    corridor.Ordered(lastAt, pos, o.Sigma, incoming, flight, terrain.Units,
                        Math.Max(speed.ObservedCruise / 100d, o.Velocity?.Mps ?? 0));
                var state = arrival.Observe(lastAt, pos, distance, move.ArrivalRadius);
                if (state == ApproachState.Suspect) return Recover(false);
                if (state != ApproachState.Moving)
                {
                    bool continuous = route.Steps.ElementAtOrDefault(Index + 1)?.GetType() == move.GetType();
                    if (move is FlyWaypoint && terrain != null && priorLeg != null && !blend) continuous = false;
                    if (continuous && move is FlyWaypoint && o.Native && o.Forward && Index > 0 &&
                        route.Steps[Index - 1] is FlyWaypoint && terrain != null)
                    {
                        if (ordered && state == ApproachState.Arrived) { Complete(); return new(ActionKind.Coast); }
                        if (state == ApproachState.Arrived) { arrival.Interrupt(); return new(ActionKind.Wait); }
                    }
                    if (state == ApproachState.Arrived) Complete();
                    return new(continuous ? ActionKind.Coast : ActionKind.Wait);
                }
                if (o.CameraDeg is not double yaw || !double.IsFinite(yaw)) return Recover(localized: false);
                if (lostFix)
                {
                    cursor.ReportProgress();
                    ResetAttempt();
                }
                double desired = ApproachBearing(pos, move, route.Steps.ElementAtOrDefault(Index + 1));
                if (move is FlyWaypoint currentLeg && priorLeg != null && terrain != null && o.Native)
                {
                    bool safe = blend && o.Height is double z && FlightCorridor.Aligned(o.Velocity, lastAt, yaw) &&
                        FlightCorridor.Clear(terrain, pos, direct, Math.Min(22, distance / terrain.Units), z);
                    desired = FlightCorridor.Pursuit(pos, priorLeg, currentLeg, safe ? nextLeg : null, mps, terrain.Units);
                    if (safe && !FlightCorridor.Clear(terrain, pos, desired, Math.Min(22, 1.65 * mps), o.Height!.Value))
                        desired = FlightCorridor.Pursuit(pos, priorLeg, currentLeg, null, mps, terrain.Units);
                }
                else if (move is FlyWaypoint && terrain != null && desired != direct)
                {
                    // Only round the corner with current evidence of clearance and forward motion.
                    if (!o.Native || o.Height is not double height || !FlightCorridor.Aligned(o.Velocity, lastAt, yaw) ||
                        !FlightCorridor.Clear(terrain, pos, desired, distance / terrain.Units, height))
                        desired = direct;
                }
                double turn = CameraCourse.Delta(desired, yaw);
                // Large corrections must actually converge. A static yaw must not renew the timer.
                double error = Math.Abs(turn);
                if (error > 45 || turningSince >= 0 && error > 12)
                {
                    if (turningSince < 0 || error < bestTurn - 5)
                    {
                        turningSince = lastAt;
                        bestTurn = error;
                        progressAt = lastAt;
                    }
                    else if (lastAt - turningSince >= StallMs) return Recover();
                }
                else if (turningSince >= 0)
                {
                    turningSince = -1;
                    progressAt = lastAt;
                }
                if (distance < bestDistance - move.ArrivalRadius / 4)
                {
                    if (double.IsFinite(bestDistance)) cursor.ReportProgress();
                    bestDistance = distance;
                    progressAt = lastAt;
                }
                else if (lastAt - progressAt >= StallMs) return Recover();
                return new(ActionKind.Execute, move, turn);
        }
        if (issued)
        {
            if (lastAt - progressAt < StallMs) return new(ActionKind.Wait);
            issued = false;
            return Recover();
        }
        issued = true;
        progressAt = lastAt;
        return new(ActionKind.Execute, step);
    }

    // Coast preserves an existing short lease across adjacent movement steps.
    // Read awaits a fresh observation after the previous action. ReleaseAll also clears
    // host motion estimates on combat entry; never resume from a pre-combat bearing.
    public async Task RunAsync(long runId, Func<CancellationToken, Task<Observation>> read,
        Func<long, Command, CancellationToken, Task> dispatch, Func<Discovery, long> addDiscovery,
        Action releaseAll, CancellationToken token, Func<CombatRotation.Step, CancellationToken, Task>? attack = null)
    {
        CancellationTokenSource? fight = null;
        Task? running = null;
        async Task StopFight()
        {
            if (fight == null) return;
            using var source = fight;
            fight = null;
            source.Cancel();
            try { await running!.ConfigureAwait(false); }
            catch (OperationCanceledException e) when (e.CancellationToken == source.Token) { }
            finally { releaseAll(); }
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (rotation != null) ArgumentNullException.ThrowIfNull(attack);
            // A route with a departure TP needs a map registration, not a pre-flight minimap fix.
            if (Index == 0 && cursor.Current is Teleport departure && !issued)
            {
                releaseAll();
                await dispatch(runId, new(ActionKind.Execute, departure), token).ConfigureAwait(false);
                issued = true;
            }
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var o = await read(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (o.AtMs <= lastAt) continue;
                var command = Next(o);
                if (command.Kind != ActionKind.Fight || running?.IsCompleted == true)
                    await StopFight().ConfigureAwait(false);
                if (command.Kind is not (ActionKind.Execute or ActionKind.Coast) && fight == null) releaseAll();
                if (!o.Obscured && !o.Interrupted && o.Discoveries != null)
                    foreach (var hit in UniqueHits(o.Discoveries))
                    {
                        token.ThrowIfCancellationRequested();
                        if (hit.MapId == route.MapId && o.MapId == hit.MapId) addDiscovery(hit);
                    }
                token.ThrowIfCancellationRequested();
                if (command.Kind == ActionKind.Finished || (!loop && cursor.Current == null))
                {
                    if (route.Steps[^1] is FlyWaypoint)
                        await dispatch(runId, new(ActionKind.Brake), token).ConfigureAwait(false);
                    return;
                }
                if (command.Kind == ActionKind.Fight && rotation != null && fight == null)
                {
                    if (!o.Reticle) await attack!(new CombatRotation.ReLock(), token).ConfigureAwait(false);
                    fight = CancellationTokenSource.CreateLinkedTokenSource(token);
                    running = rotation.RunAsync(attack!, fight.Token);
                }
                if (command.Kind is ActionKind.Execute or ActionKind.Recover or ActionKind.Review)
                    await dispatch(runId, command, token).ConfigureAwait(false);
            }
        }
        finally
        {
            try { await StopFight().ConfigureAwait(false); }
            finally { releaseAll(); }
        }
    }
}
