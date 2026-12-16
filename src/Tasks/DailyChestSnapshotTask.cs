using APAPNext.Core.Storage;
using APAPNext.Games.AzurPromilia.Navigation;
using Point = APAPNext.Tasks.DailyChestManifest.Point;

namespace APAPNext.Tasks;

public static class DailyChestSnapshotTask
{
    public sealed record Failure(long RunId, string PointId, Exception Error);

    // Each positioning operation waits for visual confirmation or a point-local timeout.
    // Capture must return a fresh, full client image acquired after the settling delay.
    public static async Task RunAsync(long runId, DailyChestManifest manifest, DateOnly day, string dataRoot, AppDb db,
        Func<Point, CancellationToken, Task<RoutePoint>> locate,
        Func<double, CancellationToken, Task> face,
        Func<string, CancellationToken, Task> resetPitch,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> captureFullJpeg,
        Action<Failure> report, Action releaseAll, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TaskCatalog.Validate("daily_chest", manifest: manifest);
        foreach (var point in manifest.Points)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var position = await locate(point, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
                    throw new InvalidDataException("Unconfirmed position");
                await face(point.TargetYawDeg, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await resetPitch(point.PitchResetAction, token).ConfigureAwait(false);
                releaseAll();
                await Task.Delay(point.SettleMs, token).ConfigureAwait(false);
                var image = await captureFullJpeg(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (image.Length < 4 || image.Span[0] != 0xff || image.Span[1] != 0xd8
                    || image.Span[^2] != 0xff || image.Span[^1] != 0xd9)
                    throw new InvalidDataException("Incomplete JPEG");

                var path = DailyChestManifest.CapturePath(dataRoot, day, point.PointId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    await File.WriteAllBytesAsync(temp, image, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    // Never replace an image already referenced by a review on a same-day rerun.
                    File.Move(temp, path);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        db.AddSnapshot(new(day, point.Region, point.PointId, point.TpId,
                            Path.GetRelativePath(dataRoot, path), position.X, position.Y, Note: point.Note));
                    }
                    catch { File.Delete(path); throw; }
                }
                finally { File.Delete(temp); }
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException)
            {
                report(new(runId, point.PointId, error));
            }
            finally { releaseAll(); }
            token.ThrowIfCancellationRequested();
        }
    }
}
