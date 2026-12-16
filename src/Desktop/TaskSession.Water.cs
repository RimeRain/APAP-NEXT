using System.Diagnostics;
using System.IO;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Tasks;

namespace APAPNext.Desktop;

internal sealed partial class TaskSession
{
    private (MapAnchor First, MapAnchor Second)? mapArrival;

    private bool LocalRecovered(bool calibrationFailed) => monitor.Latest is { } p &&
        p.Frame.ReceivedAt > lastFix && !Expired(p.Frame) &&
        PatrolFixRecovery.CanResumeFlight(p.Stable, calibrationFailed, p.Camera);

    private bool FlightClear(FrameSnapshot frame, CancellationToken token)
    {
        var hud = vision.Read(frame, token, out _, hud: true, departure: true);
        return hud.Contains("flightControls") && !hud.Overlaps(["combat", "overlay"]) &&
            !vision.Locked(frame) && !Expired(frame) && game.Foreground;
    }

    private async Task<PatrolTask.Observation?> RecoverFlight(FlyWaypoint goal, int reference,
        Stopwatch stalled, bool calibrationFailed, CancellationToken token)
    {
        using var heading = monitor.CreateWaterHeading();
        double previous = double.PositiveInfinity;
        for (int segment = 0; segment <= 7 && stalled.Elapsed.TotalSeconds < 90; segment++)
        {
            await Prepare(token, force: true, water: goal);
            phase = "核对大地图与小地图";
            for (int i = 0; i < 24 && mapArrival == null; i++)
            {
                if (LocalRecovered(calibrationFailed)) return null;
                await Task.Delay(50, token);
            }
            if (monitor.Absolute is not { } start || start.MapId != mapId ||
                Stopwatch.GetElapsedTime(start.Time).TotalSeconds > 7) throw new FixTimeout();
            if (mapArrival is { } pair)
            {
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    var frame = await Fresh(token);
                    if (FlightClear(frame, token))
                        return new((long)(frame.ReceivedAt * (1000d / Stopwatch.Frequency)), mapId, null,
                            FlightPosture.Airborne, MapArrival: pair);
                    await Task.Delay(60, token);
                }
                throw new FixTimeout();
            }
            if (start.Distance(goal) >= previous - 2)
                throw new InvalidDataException("大地图复核未见向当前航点前进，已停止推算");
            previous = start.Distance(goal);
            if (segment == 7 || stalled.Elapsed.TotalSeconds >= 90) break;
            if (!(start.Margin <= goal.ArrivalRadius * .75))
                throw new InvalidDataException("大地图配准误差过大，已停止推算");
            var leg = new WaterLeg(start, goal, monitor.Map!.UnitsPerMeter, reference);
            if (leg.Recheck) throw new FixTimeout();
            await FlySegment(leg, heading, stalled, calibrationFailed, token);
            if (LocalRecovered(calibrationFailed)) return null;
            await Task.Delay(450, token);
            if (LocalRecovered(calibrationFailed)) return null;
        }
        throw new InvalidDataException("大地图分段飞行超出航点预算");
    }

    private async Task FlySegment(WaterLeg leg, ArrowHeading heading, Stopwatch stalled, bool calibrationFailed, CancellationToken token)
    {
        // OCR runs at most one frame at a time on a separate reader. Never block W renewal.
        using var reader = new RoiOcr();
        Task<int?>? speed = null;
        long sampled = 0, after = Stopwatch.GetTimestamp(), held = 0, turned = 0;
        static long Ms(long stamp) => (long)(stamp * (1000d / Stopwatch.Frequency));
        var signal = new WaterSignal(Ms(after));
        bool Pause(WaterSignal.Decision decision)
        {
            if (held != 0) input.ReleaseAll();
            held = 0;
            phase = $"分段飞行 · 停稳复核 · {signal.Reason} · 已飞 {leg.Meters:F1} 米";
            if (decision == WaterSignal.Decision.Timeout)
                throw new FixTimeout(detail: $"分段飞行复核超时 · {signal.Reason}");
            return decision == WaterSignal.Decision.Recheck;
        }
        try
        {
            while (!leg.Recheck && stalled.Elapsed.TotalSeconds < 90)
            {
                token.ThrowIfCancellationRequested();
                if (LocalRecovered(calibrationFailed)) return;
                if (!game.Foreground) throw new InvalidDataException("分段飞行停止，游戏不在前台");
                if (slot.Latest is not { } frame || frame.ReceivedAt <= after)
                {
                    if (Stopwatch.GetElapsedTime(after).TotalMilliseconds > 200 &&
                        Pause(signal.Reject(Ms(Stopwatch.GetTimestamp()), held != 0, "超过 200 ms 未收到新画面"))) return;
                    await Task.Delay(5, token);
                    continue;
                }
                after = frame.ReceivedAt;
                var hud = vision.Read(frame, token, out _, hud: true, departure: true);
                if (hud.Contains("combat")) throw new InvalidDataException("分段飞行停止，检测到战斗界面");
                if (hud.Contains("overlay")) throw new InvalidDataException("分段飞行停止，检测到界面遮挡");
                if (vision.Locked(frame)) throw new InvalidDataException("分段飞行停止，检测到锁定准星");
                var arrow = heading.ReadHud(frame);
                long now = Stopwatch.GetTimestamp();
                if (held != 0 && !input.IsHeld('W')) throw new InvalidDataException("分段飞行停止，前进输入已中断");
                var decision = held != 0 && Stopwatch.GetElapsedTime(held, now).TotalMilliseconds > 200
                    ? signal.Reject(Ms(now), true, "控制间隔超过 200 ms")
                    : signal.Observe(Ms(now), Ms(after), arrow, hud.Contains("flightControls"), held != 0);
                if (decision != WaterSignal.Decision.Move)
                {
                    if (Pause(decision)) return;
                    continue;
                }
                leg.Profile.Observe(Ms(after), FlightProfile.ReadSatiety(frame, true));
                var bearing = arrow!.Bearing;
                // Apply new evidence only to future intervals, never to time already flown.
                var panel = leg.Panel.At(held / (double)Stopwatch.Frequency);
                if (held != 0)
                {
                    if (!input.IsHeld('W') || !leg.Advance(Stopwatch.GetElapsedTime(held, now).TotalSeconds, bearing, panel))
                        throw new InvalidDataException("推算中断，前进输入或画面间隔异常");
                    if (leg.Recheck) return;
                }
                if (speed is { IsCompleted: true })
                {
                    if (await speed is int value)
                        leg.Panel.Observe(value, sampled / (double)Stopwatch.Frequency, now / (double)Stopwatch.Frequency);
                    speed = null;
                }
                if (speed == null && (sampled == 0 || Stopwatch.GetElapsedTime(sampled).TotalMilliseconds >= 350))
                {
                    sampled = frame.ReceivedAt;
                    speed = Task.Run(() => vision.ReadSpeed(reader, frame, token), token);
                }
                // A short forward probe aligns the player arrow with the actual camera.
                double turn = leg.Turn(bearing);
                if (leg.Seconds > 2 && Math.Abs(turn) > 45)
                    throw new InvalidDataException("推算航向未收敛，停止前进");
                phase = $"大地图分段飞行 · {leg.Meters:F1} 米 · {(panel == null ? "参考" : "面板")} {leg.Speed:F1} m/s";
                token.ThrowIfCancellationRequested();
                if (Expired(frame) || LocalRecovered(calibrationFailed)) return;
                input.Sustain('W');
                held = now;
                if (leg.Seconds >= .3 && Math.Abs(turn) > 4 && Stopwatch.GetElapsedTime(turned).TotalMilliseconds >= 180)
                {
                    actions.Turn(Math.Clamp(turn * .65, -30, 30));
                    turned = now;
                }
            }
        }
        finally
        {
            input.ReleaseAll();
            if (speed != null) await speed;
        }
    }
}
