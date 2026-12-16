using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using APAPNext.Windows.Capture;
using System.Diagnostics;

static ArrowHeading LoadHeading() => new(System.IO.File.ReadAllBytes(
    Environment.GetEnvironmentVariable("APAP_ARROW_ONNX") ?? throw new Exception("Set APAP_ARROW_ONNX")));

if (args is ["--compare-minimap", var anchorX, var anchorY])
    return await CompareProbe.Run(double.Parse(anchorX, System.Globalization.CultureInfo.InvariantCulture),
        double.Parse(anchorY, System.Globalization.CultureInfo.InvariantCulture));
if (args is ["--button-check", var panelRoute]) return await LandingProbe.Run(panelRoute, buttonOnly: true);
if (args is ["--landing-check", var routeFile]) return await LandingProbe.Run(routeFile);
if (args is ["--icons"]) return await IconProbe.Run();

if (args is ["--turn-walk", var folderPath, var modelPath, var seed])
{
    Environment.SetEnvironmentVariable("APAP_MAP_DIR", folderPath);
    Environment.SetEnvironmentVariable("APAP_ARROW_ONNX", modelPath);
    var coordinates = seed.Split(',');
    if (coordinates.Length != 2) return 2;
    using var model = LoadHeading();
    using var local = new MinimapTracker(WorldMap.Load(), double.Parse(coordinates[0], System.Globalization.CultureInfo.InvariantCulture),
        double.Parse(coordinates[1], System.Globalization.CultureInfo.InvariantCulture));
    return await TurnProbe.Run(local, model);
}

if (args is ["--ocr-check", var ocrImage, var rectangle])
{
    var bounds = rectangle.Split(',').Select(int.Parse).ToArray();
    if (bounds.Length != 4) return 2;
    using var source = OpenCvSharp.Cv2.ImDecode(System.IO.File.ReadAllBytes(ocrImage), OpenCvSharp.ImreadModes.Color);
    var bytes = new byte[checked(source.Width * source.Height * 4)];
    using var bgra = OpenCvSharp.Mat.FromPixelData(source.Height, source.Width, OpenCvSharp.MatType.CV_8UC4, bytes);
    OpenCvSharp.Cv2.CvtColor(source, bgra, OpenCvSharp.ColorConversionCodes.BGR2BGRA);
    var saved = new FrameSnapshot(bytes, source.Width * 4, new Viewport(0, 0, source.Width, source.Height));
    using var ocr = new RoiOcr();
    var lines = ocr.Read(saved, new(bounds[0], bounds[1], bounds[2], bounds[3]));
    foreach (var line in lines) Console.WriteLine(line);
    return lines.Count > 0 ? 0 : 1;
}

if (args is ["--heading-check", var hudFile])
{
    using var model = LoadHeading();
    using var hud = OpenCvSharp.Cv2.ImDecode(System.IO.File.ReadAllBytes(hudFile), OpenCvSharp.ImreadModes.Unchanged);
    using var patch = new OpenCvSharp.Mat(hud, new OpenCvSharp.Rect(128, 107, 33, 33));
    Console.WriteLine(model.Infer(patch));
    return 0;
}

if (args is ["--walk" or "--walk-from-map", var mapFolder, var arrowPath])
{
    Environment.SetEnvironmentVariable("APAP_MAP_DIR", mapFolder);
    var report = new List<string>();
    try { return await WalkProbe.Run(WorldMap.Load(), ReadArrow(arrowPath), report, args[0] == "--walk-from-map"); }
    catch (Exception ex) { report.Add(ex.Message); return 1; }
    finally
    {
        var dir = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data"));
        System.IO.File.WriteAllLines(System.IO.Path.Combine(dir.FullName, $"walk-{Guid.NewGuid():N}.txt"), report);
        foreach (var line in report) Console.WriteLine(line);
    }
}

if (args.Length > 1 || (args.Length == 1 && args[0] is not ("--felis" or "--click-close" or "--corner" or "--local-keys" or "--keys" or "--map-once" or
    "--heading" or "--minimap" or "--hud" or "--player" or "--felis-offline" or "--access" or "--move-center" or "--click-center" or "--panic" or "--focus" or "--timeout")))
{
    Console.Error.WriteLine("每次只能指定一个已知测试项目");
    return 2;
}
if (args.Contains("--local-keys"))
{
    var thread = new Thread(() =>
    {
        var window = new System.Windows.Window { Title = "APAP-Next · Input probe", Width = 360, Height = 140 };
        window.Content = "F23 / F24 · input release check";
        window.Loaded += async (_, _) =>
        {
            var local = new GameWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle, (uint)Environment.ProcessId);
            try
            {
                window.Activate();
                await Task.Delay(400);
                await Task.Run(() => CheckKeys(local, () => window.Dispatcher.Invoke(() => window.Hide())));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { window.Close(); }
        };
        new System.Windows.Application().Run(window);
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return Environment.ExitCode;
}
static byte[] ReadArrow(string path)
{
    var mask = System.IO.File.ReadAllBytes(path);
    if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(mask)) != "62EC4B9211472207E75FF9C2B61BBBBD3612A9A242C7ED5741E895AAE7B4800B")
        throw new Exception("Unexpected mask version");
    return mask;
}
if (args.Contains("--felis-offline")) return AtlasOffline.Run(WorldMap.Load());
var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
Console.WriteLine($"PID {game.Pid}, foreground={game.Foreground}");
var slot = new FrameSlot();
if (args.FirstOrDefault() is "--minimap" or "--heading")
{
    using var heading = args[0] == "--heading" ? LoadHeading() : null;
    var world = WorldMap.Load();
    var anchor = world.Seed?.Split(',');
    if (anchor?.Length != 2) throw new ArgumentException("请提供 APAP_ANCHOR=X,Y");
    using var tracker = new MinimapTracker(world, double.Parse(anchor[0], System.Globalization.CultureInfo.InvariantCulture),
        double.Parse(anchor[1], System.Globalization.CultureInfo.InvariantCulture));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var stream = new WgcCapture(game, slot).RunAsync(timeout.Token);
    int hits = 0, count = 0;
    long? previous = null;
    try
    {
        while (count < 30 && !tracker.NeedsAnchor)
        {
            await Task.Delay(100, timeout.Token);
            if (stream.IsCompleted) { await stream; break; }
            if (slot.Latest is not { } frame || frame.ReceivedAt == previous) continue;
            previous = frame.ReceivedAt;
            count++;
            var timer = Stopwatch.StartNew();
            var fix = tracker.Track(frame);
            if (fix == null) { Console.WriteLine($"miss {tracker.Diagnostic}"); continue; }
            if (heading != null)
            {
                var vector = heading.Read(frame, fix);
                if (vector == null) { Console.WriteLine("heading miss"); continue; }
                Console.Write($"bearing={vector.Bearing:F2} strength={vector.Strength:F3} ");
            }
            hits++;
            Console.WriteLine($"({fix.X:F2},{fix.Y:F2}) score={fix.Score:F3} margin={fix.Margin:F3} scale={fix.Scale:F3} {timer.Elapsed.TotalMilliseconds:F1}ms");
        }
    }
    finally
    {
        timeout.Cancel();
        try { await stream; } catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
    }
    Console.WriteLine($"hits={hits}/{count} needsAnchor={tracker.NeedsAnchor}");
    return hits == 30 ? 0 : 1;
}
if (args.FirstOrDefault() is "--felis" or "--player" or "--hud")
{
    var map = args[0] == "--hud" ? null : WorldMap.Load();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var stream = new WgcCapture(game, slot).RunAsync(timeout.Token);
    FrameSnapshot snapshot;
    try
    {
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (slot.Latest is { } captured)
            {
                snapshot = captured;
                break;
            }
            if (await Task.WhenAny(stream, Task.Delay(20, timeout.Token)) == stream) await stream;
        }
    }
    finally
    {
        timeout.Cancel();
        try { await stream; } catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
    }
    if (args[0] == "--hud")
    {
        var view = snapshot.Content;
        using var raw = OpenCvSharp.Mat.FromPixelData(snapshot.Bgra.Length / snapshot.Stride, snapshot.Stride / 4,
            OpenCvSharp.MatType.CV_8UC4, snapshot.Bgra.ToArray(), snapshot.Stride);
        using var hud = new OpenCvSharp.Mat(raw, new OpenCvSharp.Rect(view.Left, view.Top, Math.Min(360, view.Width), Math.Min(340, view.Height)));
        var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data"));
        var path = System.IO.Path.Combine(folder.FullName, $"hud-{Guid.NewGuid():N}.png");
        if (!OpenCvSharp.Cv2.ImWrite(path, hud)) throw new Exception("截图失败");
        Console.WriteLine($"{view.Width}x{view.Height} {path}");
        return 0;
    }
    var result = BigMapRegistrar.Register(snapshot, map!);
    if (args[0] == "--player")
    {
        var mask = ReadArrow(Environment.GetEnvironmentVariable("APAP_ARROW_MASK") ?? throw new Exception("Set APAP_ARROW_MASK"));
        var arrow = BigMapArrow.Find(snapshot, mask);
        Console.WriteLine($"arrow={arrow} inliers={result.Inliers}/{result.Matches} worldPerPixel={Math.Sqrt(result.A * result.A + result.B * result.B):F4}");
        if (arrow is not { Unique: true }) return 5;
        var player = result.ToWorld(arrow.X, arrow.Y);
        Console.WriteLine($"player=({player.X:F2},{player.Y:F2})");
        return 0;
    }
    var center = result.ToWorld(snapshot.Content.Width / 2.0, snapshot.Content.Height / 2.0);
    Console.WriteLine($"{result.MapId} viewportCenter=({center.X:F2},{center.Y:F2}) inliers={result.Inliers}/{result.Matches} maxResidualWorld={result.MaxResidualWorld:F2}");
    return 0;
}
if (args.Contains("--access"))
{
    var access = InputAccess.Inspect(game);
    Console.WriteLine($"Host={access.Host}, game={access.Target}: {access.Message}");
    return access.Allowed ? 0 : 3;
}
if (args.FirstOrDefault() is "--panic" or "--focus" or "--timeout")
{
    using var guard = new ForegroundInput(game, slot);
    const ushort probeKey = 0x87; // F24
    if (!game.Foreground || ForegroundInput.IsDown(probeKey) || ForegroundInput.IsDown(0x7B) || ForegroundInput.IsDown(0x13))
        throw new InvalidOperationException("请将游戏切到前台并松开 F24、F12 和 Pause");
    var expected = args[0] switch { "--panic" => "急停", "--focus" => "失焦保护", _ => "持键超时" };
    var duration = args[0] == "--timeout" ? 500 : 8000;
    guard.KeyDown(probeKey, duration);
    if (!SpinWait.SpinUntil(() => ForegroundInput.IsDown(probeKey), 100)) throw new Exception("未观察到 F24 按下");
    Console.WriteLine($"F24 已按下，等待{expected}");
    if (!guard.Token.WaitHandle.WaitOne(duration + 500) || !SpinWait.SpinUntil(() => !ForegroundInput.IsDown(probeKey), 200))
        throw new Exception("未观察到保护停止或 F24 释放");
    var end = Stopwatch.GetTimestamp();
    var latency = Stopwatch.GetElapsedTime(guard.ExpiredDeadline ?? guard.StopStartedAt, end).TotalMilliseconds;
    Console.WriteLine($"{guard.StopReason}, release={latency:F2}ms, held={guard.HeldCount}");
    return guard.StopReason == expected && guard.HeldCount == 0 && latency is >= 0 and < 100 ? 0 : 1;
}
if (args.Contains("--map-once"))
{
    using var input = new ForegroundInput(game, slot);
    if (!game.Foreground || ForegroundInput.IsDown(0x4D)) throw new Exception("Need foreground game and free M key");
    await input.KeyTapAsync(0x4D, input.Token, 50);
    Console.WriteLine($"M 50ms, held={input.HeldCount}, error={input.LastSendError}, foreground={game.Foreground}");
    return 0;
}
if (args.Contains("--keys")) { CheckKeys(game); return 0; }
static void CheckKeys(GameWindow game, Action? loseFocus = null)
{
    var slot = new FrameSlot();
    const ushort f24 = 0x87, f23 = 0x86;
    foreach (var mode in new[] { "watchdog", "panic", "stop", "focus" })
    {
        if (mode == "focus" && loseFocus == null) break;
        using var input = new ForegroundInput(game, slot, f23);
        if (!game.Foreground || ForegroundInput.IsDown(f24) || ForegroundInput.IsDown(f23))
            throw new Exception("Need foreground game and free F23/F24");
        input.KeyDown(f24, mode == "watchdog" ? 250 : 2000);
        if (!SpinWait.SpinUntil(() => ForegroundInput.IsDown(f24), 100))
            throw new Exception($"F24 down not observed, error={input.LastSendError}, fg={game.Foreground}");
        var time = Stopwatch.StartNew();
        if (mode == "panic") input.KeyDown(f23);
        if (mode == "stop") input.Stop("probe");
        if (mode == "focus") loseFocus!();
        if (!SpinWait.SpinUntil(() => !ForegroundInput.IsDown(f24) && !ForegroundInput.IsDown(f23), 1000))
            throw new Exception("Key release not observed");
        time.Stop();
        if (!input.Token.WaitHandle.WaitOne(500) || input.HeldCount != 0 ||
            (mode == "panic" && (input.StopReason != "急停" || time.ElapsedMilliseconds >= 100)) ||
            (mode == "focus" && input.StopReason != "失焦保护") ||
            (mode == "watchdog" && input.StopReason != "持键超时")) throw new Exception("Unexpected stop");
        Console.WriteLine($"{mode}: {time.Elapsed.TotalMilliseconds:F2}ms, held={input.HeldCount}");
    }
    return;
}
var capture = new WgcCapture(game, slot);
using var stop = new CancellationTokenSource();
var task = capture.RunAsync(stop.Token);
try
{
    if (args.FirstOrDefault() is "--click-close" or "--corner" or "--move-center" or "--click-center")
    {
        using var mouse = new ForegroundInput(game, slot);
        var wait = Stopwatch.StartNew();
        while (slot.Latest == null && wait.ElapsedMilliseconds < 3000)
            if (await Task.WhenAny(task, Task.Delay(20, mouse.Token)) == task) await task;
            else mouse.Token.ThrowIfCancellationRequested();
        if (args[0] == "--corner")
        {
            var snapshot = slot.Latest ?? throw new Exception("没有画面");
            var view = snapshot.Content;
            int w = Math.Min(400, view.Width), h = Math.Min(220, view.Height);
            var data = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
                snapshot.Bgra.Span.Slice((view.Top + row) * snapshot.Stride + (view.Left + view.Width - w) * 4, w * 4)
                    .CopyTo(data.AsSpan(row * w * 4));
            var image = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, data, w * 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            var directory = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data"));
            using var file = System.IO.File.Create(System.IO.Path.Combine(directory.FullName, $"corner-{Guid.NewGuid():N}.png"));
            encoder.Save(file);
            Console.WriteLine($"{view.Width}x{view.Height} offset={view.Width-w},0 {file.Name}");
            return 0;
        }
        if (args[0] == "--click-close")
        {
            var snapshot = slot.Latest ?? throw new Exception("没有画面");
            var view = snapshot.Content;
            if (view.Width != 1920 || view.Height != 1080) return 4;
            int Light(int x, int y)
            {
                var i = (view.Top + y) * snapshot.Stride + (view.Left + x) * 4;
                var bytes = snapshot.Bgra.Span;
                return (bytes[i] + bytes[i + 1] + bytes[i + 2]) / 3;
            }
            // Only the manually reviewed 1080p menu: four bright diagonal petals and dark gaps.
            int best = 0, cx = 0, cy = 0;
            for (int x = 1865; x <= 1872; x++)
            for (int y = 41; y <= 49; y++)
            {
                int score = 0;
                for (int d = 6; d <= 14; d++)
                {
                    if (Light(x-d,y-d) > 145 && Light(x+d,y-d) > 145 && Light(x-d,y+d) > 145 && Light(x+d,y+d) > 145 &&
                        Light(x-d,y) < 90 && Light(x+d,y) < 90 && Light(x,y-d) < 90 && Light(x,y+d) < 90) score++;
                }
                if (score > best) (best, cx, cy) = (score, x, y);
            }
            if (best < 6 || slot.Latest?.Content != view || !game.Foreground) return 4;
            mouse.ClickNormalized((cx + 0.5) / view.Width, (cy + 0.5) / view.Height);
        }
        else if (args[0] == "--move-center") Console.WriteLine($"Cursor={mouse.MoveNormalized(0.5, 0.5)}");
        else mouse.ClickNormalized(0.5, 0.5);
        Console.WriteLine($"{args[0]}, held={mouse.HeldCount}, foreground={game.Foreground}");
        return mouse.HeldCount == 0 && game.Foreground ? 0 : 1;
    }
    var clock = Stopwatch.StartNew();
    long previous = 0;
    for (var i = 0; i <= 10; i++)
    {
        if (await Task.WhenAny(task, Task.Delay(1000)) == task) await task;
        var current = capture.Count;
        var fps = (current - previous) / clock.Elapsed.TotalSeconds;
        clock.Restart();
        previous = current;
        if (slot.Latest is not { } frame) { Console.WriteLine("No frame"); continue; }
        var rect = frame.Content;
        var bright = 0;
        for (var j = 0; j < frame.Bgra.Length; j += 4092)
            if (frame.Bgra.Span[j] > 15) bright++;
        Console.WriteLine($"{fps:F1} fps, fg={game.Foreground}, {rect.Left},{rect.Top} {rect.Width}x{rect.Height}, age={Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds:F1}ms, lit={bright}");
    }
    if (capture.Count == 0) throw new Exception("No frames received");
}
finally
{
    stop.Cancel();
    try { await task; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
}
return 0;
