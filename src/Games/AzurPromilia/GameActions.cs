using System.Diagnostics;
using APAPNext.Core.Engine;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia.Combat;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Perception;

namespace APAPNext.Games.AzurPromilia;

public sealed class GameActions(IInputBackend input, double ppd)
{
    public async Task Unstick(Movement movement, CancellationToken token)
    {
        input.ReleaseAll();
        aligning = false;
        try
        {
            // Keep flight altitude and the vertical ledger intact. Reobserve before resuming.
            await input.KeyTapAsync(movement is FlyWaypoint ? 'D' : 'S', token, 180);
        }
        finally { input.ReleaseAll(); }
    }

    public void Turn(double delta) => input.MoveMouseRelative((int)Math.Round(Math.Clamp(delta, -35, 35) * ppd), 0);

    public async Task Pitch(string preset, CancellationToken token)
    {
        if (preset == "keep") return;
        input.MoveMouseRelative(0, (int)(-100 * ppd));
        await Task.Delay(200, token);
        input.MoveMouseRelative(0, (int)((preset == "level" ? 90 : 105) * ppd));
        await Task.Delay(200, token);
    }

    private bool aligning;
    public void Move(double delta)
    {
        aligning = Math.Abs(delta) > (aligning ? 12 : 45);
        if (aligning) input.KeyUp('W');
        else input.Sustain('W');
        if (Math.Abs(delta) > 2) Turn(aligning ? Math.Clamp(delta * .42, -18, 18) : Math.Clamp(delta * .25, -8, 8));
    }

    public async Task Attack(CombatRotation.Step action, CancellationToken token)
    {
        try { await ExecuteAttack(action, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // PatrolTask distinguishes rotation cancellation from a stopped input session.
            throw new OperationCanceledException(token);
        }
    }

    private Task ExecuteAttack(CombatRotation.Step action, CancellationToken token) => action switch
    {
        CombatRotation.Switch s => input.KeyTapAsync((ushort)('0' + s.Slot), token),
        CombatRotation.Skill s => input.KeyTapAsync(s.Key[0], token),
        CombatRotation.Dodge => input.KeyTapAsync(0x10, token),
        CombatRotation.ReLock => input.MouseTapAsync(true, 45, token),
        CombatRotation.HeavyAttack h => input.MouseTapAsync(false, h.HoldMs, token),
        CombatRotation.Attack => input.MouseTapAsync(false, 45, token),
        _ => throw new InvalidDataException("未知排招动作")
    };

    public async Task Launch(ushort key, Func<CancellationToken, Task<FrameSnapshot>> next, TaskVision vision, CancellationToken token)
    {
        try
        {
            // Each tap must release Space before the next one. Never credit these taps
            // toward a subsequent altitude hold, which requires a new airborne observation.
            int taps = key == 32 ? 3 : 1;
            for (int i = 0; i < taps; i++)
            {
                token.ThrowIfCancellationRequested();
                var frame = await next(token);
                var hits = vision.Read(frame, token, out _, hud: true, departure: true);
                if (hits.Overlaps(["combat", "overlay"]) || vision.Locked(frame) ||
                    Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 200 ||
                    !hits.Overlaps(["ground", "mounted", "airborne"])) return;
                if (i == 0 && hits.Contains("airborne")) return;
                await input.KeyTapAsync(key, token, key == 32 ? 65 : 45);
                if (i + 1 < taps) await Task.Delay(90, token);
            }
        }
        finally { input.ReleaseAll(); }
    }

    public async Task<AdventureMap> OpenRegion(WorldMap map, bool change, TaskVision vision,
        Func<CancellationToken, Task<FrameSnapshot>> fresh, CancellationToken token)
    {
        bool opened = false, clickedWorld = false, clickedRegion = false;
        WorldMap? other = null;
        string reason = "未确认地图层级";
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var frame = await fresh(token);
            var view = vision.ReadMap(frame, token);
            if (view.Layer == MapLayer.Unknown)
            {
                if (!opened && !clickedWorld && !clickedRegion)
                {
                    var hud = await fresh(token);
                    if (vision.WorldReady(hud, token) &&
                        Stopwatch.GetElapsedTime(hud.ReceivedAt).TotalMilliseconds <= 750)
                    {
                        await input.KeyTapAsync('M', token);
                        opened = true;
                        await Task.Delay(900, token);
                        continue;
                    }
                }
                reason = "未确认地图，请打开冒险地图或世界地图后重试";
            }
            else
            {
                if (view.TitleConflict || view.MarkingPanel)
                {
                    reason = view.TitleConflict ? "地图区域名冲突" : "请先关闭地图标记面板";
                    await Task.Delay(300, token);
                    continue;
                }
                if (view.Layer == MapLayer.Adventure && view.Region == null)
                {
                    // A boss banner can hide the region name. Match the terrain without requiring a player arrow.
                    bool Matches(WorldMap atlas)
                    {
                        token.ThrowIfCancellationRequested();
                        try { BigMapRegistrar.Register(frame, atlas); return true; }
                        catch (InvalidDataException) { return false; }
                    }
                    if (Matches(map)) view = view with { Region = map.Id };
                    else
                    {
                        other ??= WorldMap.Load(map.Id == "felis" ? "sprout_valley" : "felis");
                        if (Matches(other)) view = view with { Region = other.Id };
                    }
                }
                if (!change && (view.Layer == MapLayer.World || view.Region != null)) return view;
                if (view.Region == map.Id) return view;
                bool world = view.Layer == MapLayer.World;
                if (change && !clickedRegion && (world || !clickedWorld) && view.ButtonFor(map.Id) is { } button)
                {
                    var rect = button.Bounds;
                    var area = frame.Content;
                    await input.ClickMapAsync((rect.X + rect.Width / 2d) / area.Width,
                        (rect.Y + rect.Height / 2d) / area.Height, token);
                    if (world) clickedRegion = true;
                    else clickedWorld = true;
                    await Task.Delay(world ? 1200 : 1000, token);
                    continue;
                }
                reason = view.Region == null && !world ? "冒险地图区域无法确认" :
                    $"当前为{view.Label}，未确认进入{AdventureMap.Name(map.Id)}，请检查地图入口或关闭侧栏";
            }
            await Task.Delay(300, token);
        }
        throw new InvalidDataException(reason);
    }

    public async Task TeleportTo(Teleport tp, WorldMap map, TaskVision vision,
        Func<CancellationToken, Task<FrameSnapshot>> fresh, CancellationToken token)
    {
        await OpenRegion(map, true, vision, fresh, token);
        var frame = await fresh(token);
        TeleportProjection? previous = null;
        PointerDrag lastDrag = default;
        double gain = .49;
        int stalled = 0;
        // Never click from the previous viewport. Re-register after every pan and retry weak frames.
        for (int pan = 0; ; pan++)
        {
            MapRegistration? registration = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (pan != 0 || attempt != 0) frame = await fresh(token);
                try { registration = BigMapRegistrar.Register(frame, map); break; }
                catch (InvalidDataException) when (attempt < 2) { await Task.Delay(300, token); }
            }
            var a = frame.Content;
            var point = TeleportProjection.Project(registration!, tp.ClickPos, a.Width, a.Height);
            token.ThrowIfCancellationRequested();
            if (previous is { } before)
            {
                double measured = before.MeasuredGain(point, lastDrag);
                if (measured >= .06)
                {
                    gain = Math.Clamp(measured, .25, 1.1);
                    stalled = 0;
                }
                else if (!point.Visible && ++stalled >= 3)
                    throw new InvalidDataException($"大地图连续三次拖动未向目标移动，已停止选择 {tp.TpId}");
            }
            if (point.Visible)
            {
                await input.ClickMapAsync(point.X, point.Y, token);
                break;
            }
            if (pan >= 12) throw new InvalidDataException($"传送点仍在可点击区域外：{tp.TpId}");
            for (int check = 0; ; check++)
            {
                var current = await fresh(token);
                var view = vision.ReadMap(current, token);
                if (view.MarkingPanel) throw new InvalidDataException("请关闭地图标记面板后再拖动");
                if (view.CanDrag(registration!.MapId) &&
                    !vision.Read(current, token, out _, only: "overlay").Contains("overlay")) break;
                if (check == 1)
                {
                    string reason = view.Layer == MapLayer.Unknown ? "未识别地图标题、区域名或右下入口" :
                        view.CanDrag(registration.MapId) ? "检测到遮挡" : $"当前为{view.Label}";
                    throw new InvalidDataException($"第 {pan + 1} 次拖动取消：{reason}，目标为{AdventureMap.Name(map.Id)}");
                }
                await Task.Delay(250, token);
            }
            previous = point;
            lastDrag = point.Plan(pan, gain);
            try { await input.DragNormalizedAsync(lastDrag, token); }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException($"第 {pan + 1} 次拖动大地图失败：{ex.Message}", ex);
            }
            await Task.Delay(550, token);
        }

        bool optionSelected = false;
        int clicks = 0, absent = 0;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(250, token);
            frame = await fresh(token);
            if (vision.TeleportButton(frame, token) is not { } first)
            {
                if (clicks > 0)
                {
                    if (++absent >= 2) return; // Landing is verified independently from fresh localization.
                }
                else if (!optionSelected && attempt >= 2 && vision.TeleportOption(frame, tp.TpId, token) is { } option)
                {
                    await input.ClickMapAsync(option.X, option.Y, token);
                    optionSelected = true;
                }
                continue;
            }
            absent = 0;
            await Task.Delay(350, token);
            frame = await fresh(token);
            if (vision.TeleportButton(frame, token) is not { } button ||
                double.Hypot(first.X - button.X, first.Y - button.Y) > .015) continue;
            if (clicks >= 3) throw new InvalidDataException($"点击后传送按钮仍可见：{tp.TpId}");
            await input.ClickMapAsync(button.X, button.Y, token);
            clicks++;
            await Task.Delay(600, token);
        }
        throw new InvalidDataException($"传送按钮状态未确认：{tp.TpId}，未起飞");
    }
}
